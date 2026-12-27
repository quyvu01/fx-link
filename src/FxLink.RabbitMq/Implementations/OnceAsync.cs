namespace FxLink.RabbitMq.Implementations;

// Runs something against the broker once however many callers ask at the same time, and runs it again after a failure
// or a Reset: a failure must not be remembered, or a broker that was down for the first call would leave what it was
// meant to declare undeclared for good. Nothing of the caller's cancellation goes into the run itself, since the
// others waiting on it would be cancelled with it; each caller only stops waiting.
internal sealed class OnceAsync(Func<CancellationToken, Task> run)
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(30);

    private readonly object _gate = new();
    private Task _task;

    public Task EnsureAsync(CancellationToken token = default)
    {
        Task task;
        lock (_gate) task = _task ??= RunAsync();
        return task.WaitAsync(token);
    }

    // The next call runs it again, for something the broker may have lost (a broker that restarted).
    public void Reset()
    {
        lock (_gate) _task = null;
    }

    private async Task RunAsync()
    {
        // The assignment of _task has to come before anything here can fail and clear it.
        await Task.Yield();
        Task self;
        lock (_gate) self = _task;
        try
        {
            using var timeout = new CancellationTokenSource(RunTimeout);
            await run(timeout.Token);
        }
        catch
        {
            lock (_gate)
                if (ReferenceEquals(_task, self))
                    _task = null;
            throw;
        }
    }
}
