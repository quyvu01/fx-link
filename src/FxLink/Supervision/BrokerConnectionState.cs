namespace FxLink.Supervision;

/// <summary>
/// Whether the application can currently reach its message broker.
/// </summary>
public enum BrokerConnectionState
{
    /// <summary>
    /// Nothing has been reported yet (the transport has not started, or it does not report). Treated as usable.
    /// </summary>
    Unknown,

    /// <summary>
    /// The broker has been reached and is working.
    /// </summary>
    Connected,

    /// <summary>
    /// The broker cannot be reached. Messages that depend on it wait instead of failing for good.
    /// </summary>
    Disconnected
}
