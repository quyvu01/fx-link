namespace FxLink.Registries.Implementations;

internal class ReceiveEndpointConfigurator : IReceiveEndpointConfigurator
{
    internal bool IsAutoDelete { get; private set; }
    internal TimeSpan? IdleTimeout { get; private set; }

    public void AutoDeleteOnIdle(TimeSpan? idleTimeout = null)
    {
        IsAutoDelete = true;
        IdleTimeout = idleTimeout;
    }
}
