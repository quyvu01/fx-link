namespace FxLink.Registries;

public interface IConsumerEndpointConfigurator : IOption
{
    /// <summary>True when <c>AutoDeleteOnIdle</c> was called: the endpoint is deleted once nothing reads from it.</summary>
    bool IsAutoDelete { get; }

    /// <summary>How long the endpoint may sit idle before it is deleted; null leaves the time to the transport.</summary>
    TimeSpan? DeleteOnIdleTime { get; }
    Uri Endpoint { get; }
}