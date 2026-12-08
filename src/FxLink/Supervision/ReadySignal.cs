namespace FxLink.Supervision;

/// <summary>
/// The "can publish now" signal behind <see cref="Abstractions.IMessageBrokerConnector.ReadyAsync"/>.
/// A connector can be started again (supervisor restart), so the signal is re-armed at every start.
/// </summary>
internal sealed class ReadySignal
{
    private volatile TaskCompletionSource _source = NewSource();

    /// <summary>Call first thing in StartAsync. A signal nobody has set yet is kept, along with its waiters.</summary>
    public void Reset()
    {
        if (_source.Task.IsCompleted) _source = NewSource();
    }

    public void Set() => _source.TrySetResult();

    public Task WaitAsync(CancellationToken token = default) => _source.Task.WaitAsync(token);

    // Asynchronous continuations: waiting publishers must not run on the thread that is starting the connector.
    private static TaskCompletionSource NewSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
