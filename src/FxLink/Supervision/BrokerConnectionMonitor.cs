using Microsoft.Extensions.Logging;

namespace FxLink.Supervision;

internal sealed class BrokerConnectionMonitor(ILogger<BrokerConnectionMonitor> logger = null) : IBrokerConnectionMonitor
{
    private readonly object _gate = new();
    private BrokerConnectionState _state = BrokerConnectionState.Unknown;
    private Exception _lastFailure;

    public BrokerConnectionState State
    {
        get
        {
            lock (_gate) return _state;
        }
    }

    public Exception LastFailure
    {
        get
        {
            lock (_gate) return _lastFailure;
        }
    }

    public event EventHandler<BrokerConnectionChangedEventArgs> Changed;

    public void ReportConnected() => Set(BrokerConnectionState.Connected, null);

    public void ReportDisconnected(Exception reason) => Set(BrokerConnectionState.Disconnected, reason);

    private void Set(BrokerConnectionState next, Exception reason)
    {
        BrokerConnectionState previous;
        lock (_gate)
        {
            previous = _state;
            if (next == BrokerConnectionState.Disconnected) _lastFailure = reason ?? _lastFailure;
            else _lastFailure = null;
            if (previous == next) return;
            _state = next;
        }

        if (next == BrokerConnectionState.Disconnected)
            logger?.LogWarning(reason, "The broker is unreachable; what depends on it waits and keeps its messages");
        else
            logger?.LogInformation("The broker is reachable ({Previous} -> {Current})", previous, next);

        Changed?.Invoke(this, new BrokerConnectionChangedEventArgs { Previous = previous, Current = next, Reason = reason });
    }
}
