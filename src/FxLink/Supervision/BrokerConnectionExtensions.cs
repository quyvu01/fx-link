namespace FxLink.Supervision;

internal static class BrokerConnectionExtensions
{
    // Runs one send or receive against the broker and tells the monitor what came of it. A failure the transport
    // recognises as the broker being unreachable becomes a BrokerUnavailableException (original inside); anything
    // else is the caller's to handle and says nothing about the broker, so the state stays as it was.
    public static async Task RunAsync(this IBrokerConnectionMonitor monitor, Func<Task> action,
        Func<Exception, bool> isBrokerUnavailable)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is not BrokerUnavailableException && isBrokerUnavailable(ex))
        {
            monitor?.ReportDisconnected(ex);
            throw new BrokerUnavailableException($"The broker is unavailable: {ex.Message}", ex);
        }

        monitor?.ReportConnected();
    }

    public static async Task<T> RunAsync<T>(this IBrokerConnectionMonitor monitor, Func<Task<T>> action,
        Func<Exception, bool> isBrokerUnavailable)
    {
        T result = default;
        await monitor.RunAsync(async () =>
        {
            result = await action();
        }, isBrokerUnavailable);
        return result;
    }

    // A connector's StartAsync runs until it is cancelled, so what it throws is a failure to start or to keep running.
    // When the transport recognises it as the broker being unreachable (the first connection could not be made, or
    // the entity it needs is missing) it is reported before the supervisor restarts the connector; any other failure
    // says nothing about the broker. The exception is rethrown unchanged for the supervisor to act on.
    public static async Task ObserveStartAsync(this IBrokerConnectionMonitor monitor, Func<Task> start,
        Func<Exception, bool> isBrokerUnavailable, CancellationToken token)
    {
        try
        {
            await start();
        }
        catch (Exception ex) when (!token.IsCancellationRequested && isBrokerUnavailable(ex))
        {
            monitor?.ReportDisconnected(ex);
            throw;
        }
    }
}
