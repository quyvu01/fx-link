using FxLink.Abstractions;
using FxLink.Entities;
using FxLink.Registries;
using Order.Consumers;

namespace Order.Definitions;

public sealed class RoutingSlipEventsDefinition : ConsumerDefinition<RoutingSlipEventsConsumer>
{
    public override void Configure(IConsumerConfigurator<RoutingSlipEventsConsumer> options)
    {
        base.Configure(options);
        options.Destination<RoutingSlipEvent>(new Uri("queue:reverse-inventory-subscription"));
    }
}
