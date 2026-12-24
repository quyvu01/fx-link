namespace FxLink.Abstractions;

/// <summary>
/// Implemented by a broker connector that knows whether its connection to the broker is up right now.
/// </summary>
/// <remarks>
/// The outbox dispatcher reads it: while the broker is unavailable it sends nothing and counts no attempt against the
/// messages that are waiting, so an outage of any length leaves them in the outbox to be sent when the broker is back
/// instead of dead-lettering them. A connector that does not implement it is treated as always available, and the
/// dispatcher falls back to recognising an outage from the failures themselves.
/// </remarks>
public interface IBrokerAvailability
{
    /// <summary>True while the connection to the broker is established; false while it is down or being recovered.</summary>
    bool IsAvailable { get; }
}
