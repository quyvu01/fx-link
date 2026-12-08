using FxLink.Abstractions;

namespace FxLink.IntegrationTests.Support;

public static class ConnectorReadiness
{
    /// <summary>
    /// Waits for <see cref="IMessageBrokerConnector.ReadyAsync"/>, but fails with the start error when
    /// StartAsync dies first — publishing would otherwise wait for a ready signal that never comes.
    /// </summary>
    public static async Task WaitUntilReadyAsync(this IMessageBrokerConnector connector, Task startTask,
        TimeSpan? timeout = null)
    {
        var ready = connector.ReadyAsync();
        var first = await Task.WhenAny(ready, startTask).WaitAsync(timeout ?? TimeSpan.FromSeconds(30));
        await first;
        if (first == startTask)
            throw new InvalidOperationException("The connector stopped before it was ready.");
    }
}
