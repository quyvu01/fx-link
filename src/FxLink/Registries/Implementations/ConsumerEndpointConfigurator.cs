namespace FxLink.Registries.Implementations;

internal sealed record ConsumerEndpointConfigurator(Uri Endpoint, bool IsAutoDelete, TimeSpan? DeleteOnIdleTime)
    : IConsumerEndpointConfigurator;