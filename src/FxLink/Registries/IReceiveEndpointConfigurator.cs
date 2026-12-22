namespace FxLink.Registries;

public interface IReceiveEndpointConfigurator
{
    void AutoDeleteOnIdle(TimeSpan? idleTimeout);
}