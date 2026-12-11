using System.Text.RegularExpressions;
using FxLink.IntegrationTests.Support;
using FxLink.Nats.Extensions;
using NATS.Client.Core;
using NATS.Client.JetStream;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// Every test uses its own stream and subject prefix, removed afterwards.
public class NatsJobTwoInstancesTests
{
    private static async Task RunAsync(Func<FxLink.Abstractions.IPublisher, TwoInstanceJobs.Recorder, Task> body)
    {
        if (!await LocalBrokers.IsReachableAsync("localhost", 4222))
            return; // No local NATS reachable — skipped, not failed.

        var name = $"fxlinktwo{Guid.NewGuid():N}";
        await using var connection = new NatsConnection(new NatsOpts { Url = "nats://localhost:4222" });
        var jetStream = new NatsJSContext(connection);
        try
        {
            await TwoInstanceJobs.RunAsync(o =>
            {
                o.AddNats(c =>
                {
                    c.Server("nats://localhost:4222");
                    c.StreamName(name);
                    c.SubjectPrefix(name);
                    c.MaxAckPending(1); // the in-memory repository takes no locks
                });
                o.UseNatsDelayScheduler();
            }, body);

            // The per-instance consumers are removed with the instance.
            var consumers = new List<string>();
            await foreach (var consumer in jetStream.ListConsumerNamesAsync(name)) consumers.Add(consumer);
            consumers.ShouldNotBeEmpty();
            // Per-instance consumer names end with the instance id.
            consumers.ShouldNotContain(x => Regex.IsMatch(x, "-[0-9a-f]{32}$"));
        }
        finally
        {
            await jetStream.DeleteStreamAsync(name);
        }
    }

    [Fact]
    public Task Every_job_runs_once_on_the_instance_that_got_its_slot() =>
        RunAsync(TwoInstanceJobs.EveryJobRunsOnceAsync);

    [Fact]
    public Task Cancel_reaches_the_instance_that_runs_the_job() =>
        RunAsync(TwoInstanceJobs.CancelReachesTheRunningInstanceAsync);
}
