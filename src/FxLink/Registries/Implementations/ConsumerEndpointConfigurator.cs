namespace FxLink.Registries.Implementations;

internal sealed record ConsumerEndpointConfigurator(Uri Endpoint, TimeSpan? DeleteOnIdleTime)
    : IConsumerEndpointConfigurator;