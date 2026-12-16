using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using FxLink.Nats.Extensions;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// Routing slip events go to the destination the slip subscribed with, and only the consumers configured with that
// destination receive them.
public class NatsRoutingSlipEventDestinationTests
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
            options.Destination<RoutingSlipEvent>(new Uri("queue:nats-event-destination-alpha"));
        }
    }

    public sealed class EventsOfBetaDefinition : ConsumerDefinition<EventsOfBetaConsumer>
    {
        public override void Configure(IConsumerConfigurator<EventsOfBetaConsumer> options)
        {
            base.Configure(options);
            options.Destination<RoutingSlipEvent>(new Uri("queue:nats-event-destination-beta"));
        }
    }

    public sealed class WarningLog(List<string> warnings) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Capture(warnings);
        public void Dispose() { }

        private sealed class Capture(List<string> warnings) : ILogger
        {
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
                Func<TState, Exception, string> formatter)
            {
                if (logLevel == LogLevel.Warning) lock (warnings) warnings.Add(formatter(state, exception));
            }
        }
    }

    private static ServiceProvider BuildProvider(string streamName, List<string> warnings = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(b =>
        {
            if (warnings is not null) b.AddProvider(new WarningLog(warnings));
        });
        services.AddFxLink(opts =>
        {
            opts.AddNats(c =>
            {
                c.Server("nats://localhost:4222");
                c.StreamName(streamName);
                c.SubjectPrefix(streamName.ToLowerInvariant());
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
        if (!await LocalBrokers.IsReachableAsync("localhost", 4222))
            return; // No local NATS container reachable — skipped, not failed.

        await using var provider = BuildProvider($"FxLinkEvt{Guid.NewGuid():N}");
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
                cfg.AddSubscription(new Uri("queue:nats-event-destination-alpha"));
                cfg.AddArgument(new EventStep { Name = "alpha" });
            });
            await executor.RunAsync(cfg =>
            {
                cfg.AddTrackingNumber(betaSlip);
                cfg.AddSubscription(new Uri("queue:nats-event-destination-beta"));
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

    [Fact]
    public async Task A_slip_subscribed_to_a_destination_nobody_listens_on_is_warned_about_and_one_with_a_listener_is_not()
    {
        if (!await LocalBrokers.IsReachableAsync("localhost", 4222))
            return; // No local NATS container reachable — skipped, not failed.

        var warnings = new List<string>();
        await using var provider = BuildProvider($"FxLinkEvt{Guid.NewGuid():N}", warnings);
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();
        var executor = provider.GetRequiredService<IRoutingSlipExecutor>();
        var lost = $"nobody-{Guid.NewGuid():N}";

        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);

            await executor.RunAsync(cfg =>
            {
                cfg.AddTrackingNumber(Guid.NewGuid());
                cfg.AddSubscription(new Uri($"queue:{lost}"));
                cfg.AddArgument(new EventStep { Name = "lost" });
            });
            await executor.RunAsync(cfg =>
            {
                cfg.AddTrackingNumber(Guid.NewGuid());
                cfg.AddSubscription(new Uri("queue:nats-event-destination-alpha"));
                cfg.AddArgument(new EventStep { Name = "heard" });
            });

            await Polling.WaitUntilAsync(() => { lock (warnings) return warnings.Any(w => w.Contains(lost)); });
            await Task.Delay(500);

            lock (warnings)
            {
                warnings.Count(w => w.Contains(lost)).ShouldBe(1); // once, though the slip published several events
                warnings.ShouldNotContain(w => w.Contains("nats-event-destination-alpha"));
            }
        }
        finally
        {
            await cts.CancelAsync();
            try { await startTask; } catch (OperationCanceledException) { }
        }
    }
}
