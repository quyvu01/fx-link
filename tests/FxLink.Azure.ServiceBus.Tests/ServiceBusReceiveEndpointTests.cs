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

// ReceiveEndpoint names the subscription of a consumer; AutoDeleteOnIdle makes the broker remove it once idle.
public class ServiceBusReceiveEndpointTests
{
    public sealed class EventsConsumer : IConsumer<RoutingSlipEvent>
    {
        public Task ConsumeAsync(IConsumeContext<RoutingSlipEvent> context, CancellationToken token = default) =>
            Task.CompletedTask;
    }

    public sealed class NamedDefinition : ConsumerDefinition<EventsConsumer>
    {
        public override void Configure(IConsumerConfigurator<EventsConsumer> options) =>
            options.ReceiveEndpoint(new Uri("queue:slip-events"));
    }

    public sealed class FiveMinutesDefinition : ConsumerDefinition<EventsConsumer>
    {
        public override void Configure(IConsumerConfigurator<EventsConsumer> options) =>
            options.ReceiveEndpoint(new Uri("queue:slip-events"), e => e.AutoDeleteOnIdle(TimeSpan.FromMinutes(5)));
    }

    public sealed class NoTimeDefinition : ConsumerDefinition<EventsConsumer>
    {
        public override void Configure(IConsumerConfigurator<EventsConsumer> options) =>
            options.ReceiveEndpoint(new Uri("queue:slip-events"), e => e.AutoDeleteOnIdle());
    }

    public sealed class FourMinutesDefinition : ConsumerDefinition<EventsConsumer>
    {
        public override void Configure(IConsumerConfigurator<EventsConsumer> options) =>
            options.ReceiveEndpoint(new Uri("queue:slip-events"), e => e.AutoDeleteOnIdle(TimeSpan.FromMinutes(4)));
    }

    private static SubscriptionModel BuildSubscription<TDefinition>()
        where TDefinition : class, IConsumerDefinition
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(options =>
        {
            options.AddServiceBus(bus =>
                bus.ConnectionString("Endpoint=sb://localhost;SharedAccessKeyName=k;SharedAccessKey=v"));
            options.AddConsumer<EventsConsumer>();
            options.AddConsumerDefinition<TDefinition>();
        });
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<ServiceBusTopologyBuilder>().Build().Topics
            .Single(t => t.MessageType == typeof(RoutingSlipEvent)).Subscriptions.Single();
    }

    [Fact]
    public void The_endpoint_names_the_subscription_and_nothing_is_deleted_by_default()
    {
        var subscription = BuildSubscription<NamedDefinition>();

        subscription.Name.ShouldBe("slip-events");
        subscription.AutoDeleteOnIdle.ShouldBeNull();
    }

    [Fact]
    public void An_idle_time_of_five_minutes_or_more_is_given_to_the_subscription()
    {
        var subscription = BuildSubscription<FiveMinutesDefinition>();

        subscription.AutoDeleteOnIdle.ShouldBe(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void AutoDeleteOnIdle_without_a_time_deletes_after_five_minutes()
    {
        BuildSubscription<NoTimeDefinition>().AutoDeleteOnIdle.ShouldBe(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void An_idle_time_under_five_minutes_is_refused()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => BuildSubscription<FourMinutesDefinition>());
    }
}
