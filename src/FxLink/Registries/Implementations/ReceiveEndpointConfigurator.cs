namespace FxLink.Registries.Implementations;

internal class ReceiveEndpointConfigurator : IReceiveEndpointConfigurator
{
    internal TimeSpan? IdleTimeout { get; private set; }

    public void AutoDeleteOnIdle(TimeSpan? idleTimeout) => IdleTimeout = idleTimeout;
}