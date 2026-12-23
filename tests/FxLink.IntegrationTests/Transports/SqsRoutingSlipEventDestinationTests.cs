using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using Amazon;
using FxLink.Aws.Sqs.Extensions;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// Routing slip events are published like any message: every consumer of RoutingSlipEvent has a queue of its own
// and receives every event.
public class SqsRoutingSlipEventDestinationTests
{
    public sealed class EventStep
    {
        public string Name { get; set; }
    }

    public sealed class EventStepActivity : IExecuteActivity<EventStep>
    {
        public Task<IExecuteResult> ExecuteAsync(IExecuteContext<EventStep> context, CancellationToken token = default) =>
            Task.FromResult(context.Completed());
    }

    public sealed class EventsOfAlphaConsumer : IConsumer<RoutingSlipEvent>
    {
        public static readonly ConcurrentBag<RoutingSlipEvent> Received = [];

        public Task ConsumeAsync(IConsumeContext<RoutingSlipEvent> context, CancellationToken token = default)
        {
            Received.Add(context.Message);
            return Task.CompletedTask;
        }
    }

    public sealed class EventsOfBetaConsumer : IConsumer<RoutingSlipEvent>
    {
        public static readonly ConcurrentBag<RoutingSlipEvent> Received = [];

        public Task ConsumeAsync(IConsumeContext<RoutingSlipEvent> context, CancellationToken token = default)
        {
            Received.Add(context.Message);
            return Task.CompletedTask;
        }
    }

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(opts =>
        {
            opts.AddSqs(c =>
            {
                c.Region(RegionEndpoint.USEast1, credential =>
                {
                    credential.ServiceUrl("http://localhost:4567");
                    credential.AccessKeyId("test");
                    credential.SecretAccessKey("test");
                });
            });
            opts.AddConsumer<EventsOfAlphaConsumer>();
            opts.AddConsumer<EventsOfBetaConsumer>();
            opts.AddRoutingSlip(cfg => cfg.AddActivity<EventStepActivity>());
        });
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Every_consumer_of_the_events_receives_the_events_of_every_subscribed_slip()
    {
        if (!await LocalBrokers.IsReachableAsync("localhost", 4567))
            return; // No local LocalStack container reachable — skipped, not failed.

        await using var provider = BuildProvider();
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();
        var executor = provider.GetRequiredService<IRoutingSlipExecutor>();
        var alphaSlip = Guid.NewGuid();
        var betaSlip = Guid.NewGuid();

        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);

            await executor.RunAsync(cfg =>
            {
                cfg.AddTrackingNumber(alphaSlip);
                cfg.AddSubscription();
                cfg.AddActivity(new EventStep { Name = "alpha" });
            });
            await executor.RunAsync(cfg =>
            {
                cfg.AddTrackingNumber(betaSlip);
                cfg.AddSubscription();
                cfg.AddActivity(new EventStep { Name = "beta" });
            });

            // Each slip has two events: its one activity completing, and the slip completing. Each consumer has a
            // queue of its own, so both receive them all.
            await Polling.WaitUntilAsync(() =>
                new[] { alphaSlip, betaSlip }.All(slip =>
                    EventsOfAlphaConsumer.Received.Count(e => e.TrackingNumber == slip) == 2 &&
                    EventsOfBetaConsumer.Received.Count(e => e.TrackingNumber == slip) == 2));
            await Task.Delay(500); // a duplicate would have arrived by now

            foreach (var received in new[] { EventsOfAlphaConsumer.Received, EventsOfBetaConsumer.Received })
            {
                received.Count(e => e.TrackingNumber == alphaSlip).ShouldBe(2);
                received.Count(e => e.TrackingNumber == betaSlip).ShouldBe(2);
            }
        }
        finally
        {
            await cts.CancelAsync();
            try { await startTask; } catch (OperationCanceledException) { }
        }
    }
}
