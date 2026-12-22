using FxLink.Abstractions;
using FxLink.Registries;
using Order.Consumers;

namespace Order.Definitions;

public sealed class RoutingSlipEventsDefinition : ConsumerDefinition<RoutingSlipEventsConsumer>
{
    public override void Configure(IConsumerConfigurator<RoutingSlipEventsConsumer> options)
    {
        base.Configure(options);
        options.ReceiveEndpoint(new Uri("queue:reverse-inventory-subscription"),
            c => c.AutoDeleteOnIdle(TimeSpan.FromSeconds(2)));
    }
}