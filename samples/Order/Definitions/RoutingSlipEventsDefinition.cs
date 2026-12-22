using FxLink.Abstractions;
using FxLink.RabbitMq.Extensions;
using FxLink.Registries;
using Order.Consumers;

namespace Order.Definitions;

public sealed class RoutingSlipEventsDefinition : ConsumerDefinition<RoutingSlipEventsConsumer>
{
    public override void Configure(IConsumerConfigurator<RoutingSlipEventsConsumer> options)
    {
        base.Configure(options);
        options.ReceiveEndpoint("reverse-inventory-subscription");
    }
}
