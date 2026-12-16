using FxLink.Abstractions;
using FxLink.Azure.ServiceBus.Extensions;
using FxLink.Azure.ServiceBus.Topology;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Extensions;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.Azure.ServiceBus.Tests;

// A consumer configured with Destination<RoutingSlipEvent> has a subscription on the topic of that destination only.
public class ServiceBusRoutingSlipEventDestinationTests
{
    public sealed class AlphaEventsConsumer : IConsumer<RoutingSlipEvent>
    {
        public Task ConsumeAsync(IConsumeContext<RoutingSlipEvent> context, CancellationToken token = default) =>
            Task.CompletedTask;
    }

    public sealed class BetaEventsConsumer : IConsumer<RoutingSlipEvent>
    {
        public Task ConsumeAsync(IConsumeContext<RoutingSlipEvent> context, CancellationToken token = default) =>
            Task.CompletedTask;
    }

    public sealed class AlphaEventsDefinition : ConsumerDefinition<AlphaEventsConsumer>
    {
        public override void Configure(IConsumerConfigurator<AlphaEventsConsumer> options)
        {
            base.Configure(options);
            options.Destination<RoutingSlipEvent>(new Uri("queue:alpha"));
        }
    }

    public sealed class BetaEventsDefinition : ConsumerDefinition<BetaEventsConsumer>
    {
        public override void Configure(IConsumerConfigurator<BetaEventsConsumer> options)
        {
            base.Configure(options);
            options.Destination<RoutingSlipEvent>(new Uri("queue:beta"));
        }
    }

    [Fact]
    public void Each_destination_of_the_events_has_a_topic_of_its_own_with_only_its_consumer_subscribed()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(options =>
        {
            options.AddServiceBus(bus =>
                bus.ConnectionString("Endpoint=sb://localhost;SharedAccessKeyName=k;SharedAccessKey=v"));
            options.AddConsumer<AlphaEventsConsumer>();
            options.AddConsumer<BetaEventsConsumer>();
            options.AddConsumerDefinition<AlphaEventsDefinition>();
            options.AddConsumerDefinition<BetaEventsDefinition>();
        });
        using var provider = services.BuildServiceProvider();

        var topics = provider.GetRequiredService<ServiceBusTopologyBuilder>().Build().Topics
            .Where(t => t.MessageType == typeof(RoutingSlipEvent)).ToArray();

        topics.Length.ShouldBe(2);
        topics.Single(t => t.Name.EndsWith(".queue-alpha")).Subscriptions.Single().ConsumerType
            .ShouldBe(typeof(AlphaEventsConsumer));
        topics.Single(t => t.Name.EndsWith(".queue-beta")).Subscriptions.Single().ConsumerType
            .ShouldBe(typeof(BetaEventsConsumer));
    }
}
