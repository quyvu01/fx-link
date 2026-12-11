using FxLink.Abstractions;
using FxLink.Registries;

namespace FxLink.Implementations.JobService;

// No retries: a retried message returns through the message's fanout exchange, so one instance's failure
// would be delivered again to every instance. The attempt state machine already covers a lost message.
internal sealed class InstanceConsumerDefinition<TConsumer> : ConsumerDefinition<TConsumer>
    where TConsumer : IConsumer
{
    public override void Configure(IConsumerConfigurator<TConsumer> options) =>
        options.UseMessageRetry(r => r.Intervals());
}
