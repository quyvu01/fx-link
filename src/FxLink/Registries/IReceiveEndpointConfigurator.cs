namespace FxLink.Registries;

public interface IReceiveEndpointConfigurator
{
    /// <summary>
    /// Deletes the endpoint once nothing has read from it for <paramref name="idleTimeout"/>. Without a time the
    /// endpoint is deleted after <see cref="FxLink.Abstractions.IInstanceConsumer.EndpointIdleTimeout"/>. A transport
    /// that cannot count the time (SQS) deletes the endpoint when this instance stops instead.
    /// </summary>
    void AutoDeleteOnIdle(TimeSpan? idleTimeout = null);
}
