namespace FxLink.Registries;

public interface IConsumerEndpointConfigurator : IOption
{
    TimeSpan? DeleteOnIdleTime { get; }
    Uri Endpoint { get; }
}