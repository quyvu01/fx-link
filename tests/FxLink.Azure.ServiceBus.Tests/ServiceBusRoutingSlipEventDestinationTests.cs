using FxLink.Abstractions;
using FxLink.Azure.ServiceBus.Extensions;
using FxLink.Azure.ServiceBus.Topology;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.Azure.ServiceBus.Tests;

// Every consumer of RoutingSlipEvent has its own subscription on the one topic of the events.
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

    [Fact]
    public void The_events_have_one_topic_with_a_subscription_for_each_consumer()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(options =>
        {
            options.AddServiceBus(bus =>
                bus.ConnectionString("Endpoint=sb://localhost;SharedAccessKeyName=k;SharedAccessKey=v"));
            options.AddConsumer<AlphaEventsConsumer>();
            options.AddConsumer<BetaEventsConsumer>();
        });
        using var provider = services.BuildServiceProvider();

        var topic = provider.GetRequiredService<ServiceBusTopologyBuilder>().Build().Topics
            .Single(t => t.MessageType == typeof(RoutingSlipEvent));

        topic.Subscriptions.Select(x => x.ConsumerType).ShouldBe([typeof(AlphaEventsConsumer), typeof(BetaEventsConsumer)],
            ignoreOrder: true);
    }
}
