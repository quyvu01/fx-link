namespace FxLink.Supervision;

/// <summary>
/// The one place that knows whether the broker can be reached. The supervisor reports a connector that has faulted,
/// and every transport reports what it learns from its own connection events and from the sends and receives it
/// makes. Anything that has to wait for the broker (the outbox dispatcher) reads <see cref="State"/> and nothing else.
/// </summary>
/// <remarks>
/// This is about reaching the broker, not about the lifecycle of the connector (see <see cref="ServerHealth"/>): a
/// transport that recovers by itself goes <see cref="BrokerConnectionState.Disconnected"/> and back without being
/// restarted.
/// </remarks>
public interface IBrokerConnectionMonitor
{
    /// <summary>
    /// The current state.
    /// </summary>
    BrokerConnectionState State { get; }

    /// <summary>
    /// Why the broker was last found unreachable; null once it is connected again.
    /// </summary>
    Exception LastFailure { get; }

    /// <summary>
    /// Raised when <see cref="State"/> changes.
    /// </summary>
    event EventHandler<BrokerConnectionChangedEventArgs> Changed;

    /// <summary>
    /// The broker was reached. Cheap to call on every success.
    /// </summary>
    void ReportConnected();

    /// <summary>
    /// The broker could not be reached.
    /// </summary>
    void ReportDisconnected(Exception reason);
}

/// <summary>
/// Event arguments for <see cref="IBrokerConnectionMonitor.Changed"/>.
/// </summary>
public sealed class BrokerConnectionChangedEventArgs : EventArgs
{
    /// <summary>
    /// The state before the change.
    /// </summary>
    public required BrokerConnectionState Previous { get; init; }

    /// <summary>
    /// The state now.
    /// </summary>
    public required BrokerConnectionState Current { get; init; }

    /// <summary>
    /// Why the broker could not be reached, when <see cref="Current"/> is <see cref="BrokerConnectionState.Disconnected"/>.
    /// </summary>
    public Exception Reason { get; init; }
}
