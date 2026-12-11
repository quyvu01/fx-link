using FxLink.Implementations.JobService.Messages;
using FxLink.JobService;
using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Abstractions.JobService;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;

namespace FxLink.IntegrationTests.Support;

// A job slot is given to one instance, so StartJob, status checks and cancel have to reach that instance and no
// other. Instance A hosts the job state machines and runs jobs, instance B only runs jobs.
public static class TwoInstanceJobs
{
    public interface ITwoInstanceJob
    {
        int Milliseconds { get; }
    }

    public sealed record InstanceName(string Value);

    public sealed class Recorder
    {
        public ConcurrentQueue<(Guid JobId, string Instance)> Runs { get; } = [];
        public ConcurrentQueue<Guid> Completed { get; } = [];
        public ConcurrentQueue<Guid> Canceled { get; } = [];
        public ConcurrentQueue<string> AttemptFaults { get; } = [];
    }

    // Generic so that the other tests' assembly scan does not pick these up.
    private sealed class Job<T>(InstanceName instance, Recorder recorder) : IJobConsumer<ITwoInstanceJob>
    {
        public async Task RunAsync(IJobConsumeContext<ITwoInstanceJob> context)
        {
            recorder.Runs.Enqueue((context.JobId, instance.Value));
            await Task.Delay(context.Job.Milliseconds, context.CancellationToken);
        }
    }

    private sealed class Outcomes<T>(Recorder recorder)
        : IConsumer<IJobCompleted>, IConsumer<IJobCanceled>, IConsumer<IJobAttemptFaulted>
    {
        public Task ConsumeAsync(IConsumeContext<IJobCompleted> context, CancellationToken token = default)
        {
            recorder.Completed.Enqueue(context.Message.JobId);
            return Task.CompletedTask;
        }

        public Task ConsumeAsync(IConsumeContext<IJobCanceled> context, CancellationToken token = default)
        {
            recorder.Canceled.Enqueue(context.Message.JobId);
            return Task.CompletedTask;
        }

        public Task ConsumeAsync(IConsumeContext<IJobAttemptFaulted> context, CancellationToken token = default)
        {
            recorder.AttemptFaults.Enqueue(context.Message.Reason);
            return Task.CompletedTask;
        }
    }

    private static ServiceProvider Build(Action<IConfigurator> transport, string name, Recorder recorder,
        bool withStateMachines)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new InstanceName(name));
        services.AddSingleton(recorder);
        services.AddFxLink(o =>
        {
            o.AddConsumer<Job<int>>();
            if (withStateMachines)
            {
                o.AddConsumer<Outcomes<int>>();
                o.AddJobConsumerStateMachines(s =>
                {
                    s.SlotWaitTime = TimeSpan.FromSeconds(1);
                    s.StatusCheckInterval = TimeSpan.FromSeconds(3);
                });
                // The in-memory repository is internal; instance A is the only one that needs it.
                var core = typeof(IPublisher).Assembly;
                services.AddSingleton(
                    core.GetType("FxLink.Abstractions.StateMachine.IStateMachineInstanceRepository`1")!,
                    core.GetType("FxLink.Implementations.StateMachines.StateMachineInstanceInMemoryRepository`1")!);
            }

            transport(o);
        });
        return services.BuildServiceProvider();
    }

    /// <summary>Starts both instances, runs <paramref name="body"/> and stops them again.</summary>
    public static async Task RunAsync(Action<IConfigurator> transport, Func<IPublisher, Recorder, Task> body)
    {
        var recorder = new Recorder();
        await using var a = Build(transport, "A", recorder, withStateMachines: true);
        await using var b = Build(transport, "B", recorder, withStateMachines: false);
        var hosted = a.GetServices<IHostedService>().Concat(b.GetServices<IHostedService>()).ToArray();
        // A first and alone: both declare shared topology, which not every broker accepts concurrently.
        foreach (var service in a.GetServices<IHostedService>()) await service.StartAsync(CancellationToken.None);
        using var ready = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await a.GetRequiredService<IMessageBrokerConnector>().ReadyAsync(ready.Token);
        foreach (var service in b.GetServices<IHostedService>()) await service.StartAsync(CancellationToken.None);
        try
        {
            await b.GetRequiredService<IMessageBrokerConnector>().ReadyAsync(ready.Token);
            await Task.Delay(2000); // both instances announce themselves

            await using var scope = a.CreateAsyncScope();
            await body(scope.ServiceProvider.GetRequiredService<IPublisher>(), recorder);
        }
        finally
        {
            foreach (var service in hosted) await service.StopAsync(CancellationToken.None);
        }
    }

    public static async Task EveryJobRunsOnceAsync(IPublisher publisher, Recorder recorder)
    {
        var jobs = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var job in jobs)
            // Long enough for several status checks.
            await publisher.SubmitJobAsync<ITwoInstanceJob>(job, new { Milliseconds = 7000 });

        await Polling.WaitUntilAsync(() => jobs.All(recorder.Completed.Contains), TimeSpan.FromSeconds(90));

        recorder.AttemptFaults.ShouldBeEmpty();
        recorder.Runs.Select(x => x.JobId).ShouldBe(jobs, ignoreOrder: true);
        recorder.Runs.Select(x => x.Instance).Distinct().ShouldBe(["A", "B"], ignoreOrder: true);
    }

    public static async Task CancelReachesTheRunningInstanceAsync(IPublisher publisher, Recorder recorder)
    {
        var jobs = Enumerable.Range(0, 2).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var job in jobs)
            await publisher.SubmitJobAsync<ITwoInstanceJob>(job, new { Milliseconds = 60000 });

        // One slot each, so one of the two jobs runs on B.
        await Polling.WaitUntilAsync(() => recorder.Runs.Count == 2, TimeSpan.FromSeconds(40));
        await Task.Delay(1000);
        foreach (var job in jobs) await publisher.CancelJobAsync(job);

        await Polling.WaitUntilAsync(() => jobs.All(recorder.Canceled.Contains), TimeSpan.FromSeconds(40));
    }
}
