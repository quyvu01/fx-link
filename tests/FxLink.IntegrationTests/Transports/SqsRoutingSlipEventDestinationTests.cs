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

// Routing slip events go to the destination the slip subscribed with, and only the consumers configured with that
// destination receive them.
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

    public sealed class EventsOfAlphaDefinition : ConsumerDefinition<EventsOfAlphaConsumer>
    {
        public override void Configure(IConsumerConfigurator<EventsOfAlphaConsumer> options)
        {
            base.Configure(options);
            options.Destination<RoutingSlipEvent>(new Uri("queue:sqs-event-destination-alpha"));
        }
    }

    public sealed class EventsOfBetaDefinition : ConsumerDefinition<EventsOfBetaConsumer>
    {
        public override void Configure(IConsumerConfigurator<EventsOfBetaConsumer> options)
        {
            base.Configure(options);
            options.Destination<RoutingSlipEvent>(new Uri("queue:sqs-event-destination-beta"));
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
            opts.AddConsumerDefinition<EventsOfAlphaDefinition>();
            opts.AddConsumerDefinition<EventsOfBetaDefinition>();
            opts.AddRoutingSlip(cfg => cfg.AddActivity<EventStepActivity>());
        });
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task A_slips_events_reach_only_the_consumers_configured_for_its_destination()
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
                cfg.AddSubscription(new Uri("queue:sqs-event-destination-alpha"));
                cfg.AddArgument(new EventStep { Name = "alpha" });
            });
            await executor.RunAsync(cfg =>
            {
                cfg.AddTrackingNumber(betaSlip);
                cfg.AddSubscription(new Uri("queue:sqs-event-destination-beta"));
                cfg.AddArgument(new EventStep { Name = "beta" });
            });

            // Each slip has two events: its one activity completing, and the slip completing.
            await Polling.WaitUntilAsync(() =>
                EventsOfAlphaConsumer.Received.Count(e => e.TrackingNumber == alphaSlip) == 2 &&
                EventsOfBetaConsumer.Received.Count(e => e.TrackingNumber == betaSlip) == 2);
            await Task.Delay(500); // a wrongly delivered copy would have arrived by now

            EventsOfAlphaConsumer.Received.Where(e => e.TrackingNumber == alphaSlip || e.TrackingNumber == betaSlip)
                .ShouldAllBe(e => e.TrackingNumber == alphaSlip);
            EventsOfBetaConsumer.Received.Where(e => e.TrackingNumber == alphaSlip || e.TrackingNumber == betaSlip)
                .ShouldAllBe(e => e.TrackingNumber == betaSlip);
        }
        finally
        {
            await cts.CancelAsync();
            try { await startTask; } catch (OperationCanceledException) { }
        }
    }
}
