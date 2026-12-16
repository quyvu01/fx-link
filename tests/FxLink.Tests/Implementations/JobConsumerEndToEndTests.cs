using FxLink.Implementations.JobService.Messages;
using FxLink.JobService;
using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Abstractions.JobService;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.Faults;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FxLink.Tests.Implementations;

public class JobConsumerEndToEndTests
{
    public interface ITestJob
    {
        string Mode { get; }
    }

    private sealed class Probe
    {
        public ConcurrentQueue<(int RetryAttempt, string Checkpoint)> Runs { get; } = [];
        public TaskCompletionSource Running { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> Outcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<string> TypedOutcome { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<IStartJob> StartJob { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<ICancelRunningJob> CancelRequests { get; } = [];
        public ConcurrentQueue<IJobAttemptCanceled> AttemptCancels { get; } = [];
    }

    private sealed class Checkpoint
    {
        public string Value { get; set; }
    }

    private sealed class TestJobConsumer(Probe probe) : IJobConsumer<ITestJob>
    {
        public async Task RunAsync(IJobConsumeContext<ITestJob> context)
        {
            context.TryGetJobState<Checkpoint>(out var checkpoint);
            probe.Runs.Enqueue((context.RetryAttempt, checkpoint?.Value));
            probe.Running.TrySetResult();

            if (context.Job.Mode == "wait") await Task.Delay(Timeout.Infinite, context.CancellationToken);
            if (context.Job.Mode == "fail-once" && context.RetryAttempt == 0)
            {
                await context.SaveJobStateAsync(new Checkpoint { Value = "half" });
                await Task.Delay(200);
                throw new InvalidOperationException("boom");
            }

            if (context.Job.Mode == "fail") throw new InvalidOperationException("boom");
        }
    }

    private sealed class TestJobConsumerDefinition : ConsumerDefinition<TestJobConsumer>
    {
        public override void Configure(IConsumerConfigurator<TestJobConsumer> options)
        {
            options.UseMessageRetry(r => r.Intervals(TimeSpan.FromMilliseconds(300)));
        }
    }

    private sealed class OutcomeConsumer(Probe probe)
        : IConsumer<IJobCompleted>, IConsumer<IJobFaulted>, IConsumer<IJobCanceled>
    {
        public Task ConsumeAsync(IConsumeContext<IJobCompleted> context, CancellationToken token = default) =>
            Set("completed");

        public Task ConsumeAsync(IConsumeContext<IJobFaulted> context, CancellationToken token = default) =>
            Set("faulted");

        public Task ConsumeAsync(IConsumeContext<IJobCanceled> context, CancellationToken token = default) =>
            Set("canceled");

        private Task Set(string outcome)
        {
            probe.Outcome.TrySetResult(outcome);
            return Task.CompletedTask;
        }
    }

    private sealed class TypedConsumer(Probe probe)
        : IConsumer<IJobStarted<ITestJob>>, IConsumer<IJobCompleted<ITestJob>>, IConsumer<Fault<ITestJob>>
    {
        public Task ConsumeAsync(IConsumeContext<IJobStarted<ITestJob>> context, CancellationToken token = default)
        {
            probe.Started.TrySetResult();
            return Task.CompletedTask;
        }

        public Task ConsumeAsync(IConsumeContext<IJobCompleted<ITestJob>> context, CancellationToken token = default)
        {
            probe.TypedOutcome.TrySetResult($"completed {context.Message.Job.Mode}");
            return Task.CompletedTask;
        }

        public Task ConsumeAsync(IConsumeContext<Fault<ITestJob>> context, CancellationToken token = default)
        {
            var error = context.Message.Exceptions[0];
            probe.TypedOutcome.TrySetResult($"faulted {context.Message.Message.Mode} {error.ExceptionType}");
            return Task.CompletedTask;
        }
    }

    private sealed class RuntimeSpy(Probe probe)
        : IConsumer<IStartJob>, IConsumer<ICancelRunningJob>, IConsumer<IJobAttemptCanceled>
    {
        public Task ConsumeAsync(IConsumeContext<IStartJob> context, CancellationToken token = default)
        {
            probe.StartJob.TrySetResult(context.Message);
            return Task.CompletedTask;
        }

        public Task ConsumeAsync(IConsumeContext<ICancelRunningJob> context, CancellationToken token = default)
        {
            probe.CancelRequests.Enqueue(context.Message);
            return Task.CompletedTask;
        }

        public Task ConsumeAsync(IConsumeContext<IJobAttemptCanceled> context, CancellationToken token = default)
        {
            probe.AttemptCancels.Enqueue(context.Message);
            return Task.CompletedTask;
        }
    }

    private static async Task RunAsync(string mode, Func<IPublisher, Guid, Probe, Task> assert,
        TimeSpan? statusCheckInterval = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Probe>();
        services.AddFxLink(cfg =>
        {
            cfg.UseInMemory();
            cfg.AddConsumer<TestJobConsumer>();
            cfg.AddConsumerDefinition<TestJobConsumerDefinition>();
            cfg.AddConsumer<OutcomeConsumer>();
            cfg.AddConsumer<TypedConsumer>();
            cfg.AddConsumer<RuntimeSpy>();
            var jobs = (IJobConsumerConfiguratorInternal)cfg.AddJobConsumerStateMachines(options =>
                {
                options.SlotWaitTime = TimeSpan.FromMilliseconds(300);
                if (statusCheckInterval is { } interval) options.StatusCheckInterval = interval;
            });
            jobs.JobStateMachineSetupCallback().InMemoryRepository();
        });

        await using var provider = services.BuildServiceProvider();
        var hosted = provider.GetServices<IHostedService>().ToArray();
        foreach (var service in hosted) await service.StartAsync(CancellationToken.None);
        await Task.Delay(300); // let the first heartbeat arrive

        await using var scope = provider.CreateAsyncScope();
        var publisher = scope.ServiceProvider.GetRequiredService<IPublisher>();
        var jobId = Guid.NewGuid();
        await publisher.SubmitJobAsync<ITestJob>(jobId, new { Mode = mode });

        await assert(publisher, jobId, provider.GetRequiredService<Probe>());

        foreach (var service in hosted) await service.StopAsync(CancellationToken.None);
    }

    private static Task<string> OutcomeOf(Probe probe) => probe.Outcome.Task.WaitAsync(TimeSpan.FromSeconds(10));

    [Fact]
    public Task Submitted_job_runs_the_job_consumer_and_completes() =>
        RunAsync("ok", async (_, _, probe) =>
        {
            (await OutcomeOf(probe)).ShouldBe("completed");
            probe.Runs.Count.ShouldBe(1);
            await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            (await probe.TypedOutcome.Task.WaitAsync(TimeSpan.FromSeconds(10))).ShouldBe("completed ok");
        });

    [Fact]
    public Task Failed_attempt_is_retried_with_the_saved_checkpoint() =>
        RunAsync("fail-once", async (_, _, probe) =>
        {
            (await OutcomeOf(probe)).ShouldBe("completed");
            probe.Runs.ToArray().ShouldBe([(0, null), (1, "half")]);
        });

    [Fact]
    public Task Job_faults_when_the_retry_policy_is_exhausted() =>
        RunAsync("fail", async (_, _, probe) =>
        {
            (await OutcomeOf(probe)).ShouldBe("faulted");
            probe.Runs.Count.ShouldBe(2);
            (await probe.TypedOutcome.Task.WaitAsync(TimeSpan.FromSeconds(10)))
                .ShouldBe("faulted fail System.InvalidOperationException");
        });

    [Fact]
    public Task Running_job_can_be_canceled() =>
        RunAsync("wait", async (publisher, jobId, probe) =>
        {
            await probe.Running.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(200);
            await publisher.CancelJobAsync(jobId, "test");
            (await OutcomeOf(probe)).ShouldBe("canceled");
        });

    [Fact]
    public Task An_attempt_that_is_given_up_on_is_told_to_stop() =>
        RunAsync("ok", async (publisher, _, probe) =>
        {
            // An attempt addressed to an instance that does not exist: nothing ever starts it.
            var attemptId = Guid.NewGuid();
            var instanceId = Guid.NewGuid();
            await publisher.PublishAsync<IStartJobAttempt>(new
            {
                JobId = Guid.NewGuid(), AttemptId = attemptId, JobTypeId = Guid.NewGuid(), InstanceId = instanceId,
                Properties = "{}"
            });

            await Polling(() => probe.CancelRequests.Any(x => x.AttemptId == attemptId));
            var cancel = probe.CancelRequests.Single(x => x.AttemptId == attemptId);
            cancel.InstanceId.ShouldBe(instanceId);
            cancel.Reason.ShouldBe(JobCancellationReasons.Abandoned);
        }, statusCheckInterval: TimeSpan.FromMilliseconds(500));

    [Fact]
    public Task An_abandoned_job_stops_without_reporting_a_cancellation() =>
        RunAsync("wait", async (publisher, _, probe) =>
        {
            var start = await probe.StartJob.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await probe.Running.Task.WaitAsync(TimeSpan.FromSeconds(10));

            await publisher.PublishAsync<ICancelRunningJob>(new
            {
                start.JobId, start.AttemptId, start.InstanceId, Reason = JobCancellationReasons.Abandoned
            });
            await Task.Delay(1000);

            probe.AttemptCancels.ShouldBeEmpty();
        });

    private static async Task Polling(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Condition was not met in time.");
            await Task.Delay(50);
        }
    }
}
