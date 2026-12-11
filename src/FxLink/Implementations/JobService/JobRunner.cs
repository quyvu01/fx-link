using FxLink.Implementations.JobService.Messages;
using FxLink.JobService;
using System.Collections.Concurrent;
using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Abstractions.JobService;
using FxLink.Configurators;
using FxLink.Registries;
using FxLink.Registries.Implementations;
using FxLink.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FxLink.Implementations.JobService;

/// <summary>
/// Runs jobs in the background of this service instance. A job outlives the StartJob delivery that
/// started it, so it gets its own DI scope and reports its outcome with messages instead of the ack.
/// </summary>
internal sealed class JobRunner(
    IServiceProvider serviceProvider,
    ServiceInstanceIdentity identity,
    ILogger<JobRunner> logger = null)
{
    private readonly ConcurrentDictionary<Guid, RunningJob> _jobs = [];
    private volatile bool _stopping;

    public Guid InstanceId => identity.Id;

    public IJobConsumerConfigurator Settings { get; } =
        serviceProvider.GetService<IJobConsumerConfigurator>() ?? new JobConsumerConfigurator();

    public bool IsRunning(Guid jobId, Guid attemptId) =>
        _jobs.TryGetValue(jobId, out var job) && job.AttemptId == attemptId;

    public void Cancel(Guid jobId, Guid attemptId, string reason)
    {
        if (_jobs.TryGetValue(jobId, out var job) && job.AttemptId == attemptId) job.Cancel(reason);
    }

    /// <summary>Starts the job and returns without waiting for it.</summary>
    public async Task StartAsync<TConsumer, TJob>(IStartJob startJob)
        where TConsumer : IJobConsumer<TJob> where TJob : class
    {
        if (_stopping)
        {
            await PublishAsync<IJobAttemptCanceled>(new
                { startJob.JobId, startJob.AttemptId, Reason = JobCancellationReasons.Shutdown });
            return;
        }

        var running = new RunningJob(startJob.AttemptId);
        if (!_jobs.TryAdd(startJob.JobId, running)) return; // redelivered StartJob
        running.Task = Task.Run(() => ExecuteAsync<TConsumer, TJob>(startJob, running));
    }

    public async Task StopAsync()
    {
        _stopping = true;
        var jobs = _jobs.Values.ToArray();
        foreach (var job in jobs) job.Cancel(JobCancellationReasons.Shutdown);
        try
        {
            await Task.WhenAll(jobs.Select(x => x.Task ?? Task.CompletedTask))
                .WaitAsync(Settings.JobCancellationTimeout);
        }
        catch (TimeoutException)
        {
            logger?.LogWarning("Some jobs did not stop within {Timeout}", Settings.JobCancellationTimeout);
        }
    }

    private async Task ExecuteAsync<TConsumer, TJob>(IStartJob startJob, RunningJob running)
        where TConsumer : IJobConsumer<TJob> where TJob : class
    {
        try
        {
            running.Source.CancelAfter(Settings.JobTimeout);
            try
            {
                await using var scope = serviceProvider.CreateAsyncScope();
                var consumer = scope.ServiceProvider.GetRequiredKeyedService<IJobConsumer<TJob>>(typeof(TConsumer));
                var job = JsonSerializer.Deserialize<TJob>(startJob.Properties,
                    MessagingConstants.JsonSerializerOptions);
                var context = new JobConsumeContext<TJob>(startJob, job,
                    scope.ServiceProvider.GetRequiredService<IPublisher>(), running.Source.Token);

                await PublishAsync<IJobAttemptStarted>(new { startJob.JobId, startJob.AttemptId });
                await PublishAsync<IJobStarted<TJob>>(new
                    { startJob.JobId, startJob.AttemptId, startJob.RetryAttempt });
                await consumer.RunAsync(context);
                await PublishAsync<IJobAttemptCompleted>(new
                    { startJob.JobId, startJob.AttemptId, Duration = context.ElapsedTime });
            }
            catch (OperationCanceledException) when (running.CancellationReason is not null)
            {
                // An abandoned attempt was already reported as faulted; saying "canceled" now could overtake that.
                if (running.CancellationReason != JobCancellationReasons.Abandoned)
                    await PublishAsync<IJobAttemptCanceled>(new
                        { startJob.JobId, startJob.AttemptId, Reason = running.CancellationReason });
            }
            catch (Exception exception)
            {
                // Canceled without a requested reason means JobTimeout elapsed.
                var error = exception is OperationCanceledException && running.Source.IsCancellationRequested
                    ? new TimeoutException($"The job exceeded its timeout of {Settings.JobTimeout}")
                    : exception;
                logger?.LogError(error, "Job {JobId} attempt {RetryAttempt} faulted", startJob.JobId,
                    startJob.RetryAttempt);
                await PublishAsync<IJobAttemptFaulted>(new
                {
                    startJob.JobId,
                    startJob.AttemptId,
                    Reason = error.Message,
                    ExceptionType = error.GetType().FullName,
                    RetryDelay = RetryDelayOf<TConsumer, TJob>(error, startJob.RetryAttempt),
                    Suspect = false
                });
            }
        }
        catch (Exception exception)
        {
            // The outcome could not be reported. The attempt state machine notices at its next status check.
            logger?.LogError(exception, "Unable to report the outcome of job {JobId}", startJob.JobId);
        }
        finally
        {
            // Only after the outcome is out, so a status check in between still answers "running".
            _jobs.TryRemove(startJob.JobId, out _);
            running.Source.Dispose();
        }
    }

    // Retry comes from the job consumer's definition; without one a failed job is not retried.
    private TimeSpan? RetryDelayOf<TConsumer, TJob>(Exception exception, int retryAttempt)
        where TConsumer : IJobConsumer<TJob> where TJob : class
    {
        var resolver = serviceProvider.GetRequiredService<IConsumerConfiguratorResolver<TConsumer>>();
        var policy = (resolver.Resolve<IMessageRetryPolicy>(typeof(TJob)) ??
                      resolver.Resolve<IMessageRetryPolicy>(typeof(TConsumer))) as MessageRetryPolicy;
        if (policy?.RetryIntervals is not { } intervals || retryAttempt >= intervals.Length) return null;
        return policy.IgnoreExceptions.Any(x => x.IsInstanceOfType(exception)) ? null : intervals[retryAttempt];
    }

    // A scope per message: a scoped publisher keeps the context of whatever it published before.
    public async Task PublishAsync<TMessage>(object values, CancellationToken token = default)
        where TMessage : class
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var publisher = scope.ServiceProvider.GetRequiredService<IPublisher>();
        await publisher.PublishAsync(MessageContractActivator.CreateFrom<TMessage>(values), token);
    }

    private sealed class RunningJob(Guid attemptId)
    {
        public Guid AttemptId { get; } = attemptId;
        public CancellationTokenSource Source { get; } = new();
        public string CancellationReason { get; private set; }
        public Task Task { get; set; }

        public void Cancel(string reason)
        {
            CancellationReason = reason;
            try
            {
                Source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The job finished in the meantime.
            }
        }
    }
}
