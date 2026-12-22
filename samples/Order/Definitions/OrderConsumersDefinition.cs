using FxLink.Abstractions;
using FxLink.Registries;
using Order.Consumers;

namespace Order.Definitions;

public sealed class OrderConsumersDefinition : ConsumerDefinition<OrderConsumers>
{
    public override void Configure(IConsumerConfigurator<OrderConsumers> options)
    {
        options.ReceiveEndpoint(new Uri("queue:some-consumer"),
            c => c.AutoDeleteOnIdle(TimeSpan.FromMinutes(5)));
    }
}