using FxLink.Implementations;
using Shouldly;
using Xunit;

namespace FxLink.Tests;

// What a transport declares only when it is first needed (RabbitMQ's retries, dead letters and delays) is declared through OnceAsync.
public class OnceAsyncTests
{
    [Fact]
    public async Task Callers_at_the_same_time_share_one_run()
    {
        var runs = 0;
        var gate = new TaskCompletionSource();
        var once = new OnceAsync(async _ =>
        {
            Interlocked.Increment(ref runs);
            await gate.Task;
        });

        var callers = Enumerable.Range(0, 50).Select(_ => once.EnsureAsync()).ToArray();
        gate.SetResult();
        await Task.WhenAll(callers);
        await once.EnsureAsync();

        runs.ShouldBe(1);
    }

    [Fact]
    public async Task A_failure_is_not_remembered_so_the_next_call_runs_again()
    {
        var runs = 0;
        var once = new OnceAsync(_ => ++runs == 1 ? throw new IOException("broker is down") : Task.CompletedTask);

        await Should.ThrowAsync<IOException>(once.EnsureAsync());
        await once.EnsureAsync();
        await once.EnsureAsync();

        runs.ShouldBe(2);
    }

    [Fact]
    public async Task A_failure_reaches_every_caller_that_was_waiting_for_the_run()
    {
        var gate = new TaskCompletionSource();
        var once = new OnceAsync(async _ =>
        {
            await gate.Task;
            throw new IOException("broker is down");
        });

        var callers = Enumerable.Range(0, 5).Select(_ => once.EnsureAsync()).ToArray();
        gate.SetResult();

        foreach (var caller in callers) await Should.ThrowAsync<IOException>(caller);
    }

    [Fact]
    public async Task A_caller_that_stops_waiting_does_not_cancel_the_run_for_the_others()
    {
        var gate = new TaskCompletionSource();
        var once = new OnceAsync(async token =>
        {
            await gate.Task.WaitAsync(token);
        });
        using var cancelled = new CancellationTokenSource();

        var impatient = once.EnsureAsync(cancelled.Token);
        var patient = once.EnsureAsync();
        await cancelled.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(impatient);
        gate.SetResult();

        await patient;
    }

    [Fact]
    public async Task After_a_reset_the_next_call_runs_again()
    {
        var runs = 0;
        var once = new OnceAsync(_ =>
        {
            runs++;
            return Task.CompletedTask;
        });

        await once.EnsureAsync();
        once.Reset();
        await once.EnsureAsync();
        await once.EnsureAsync();

        runs.ShouldBe(2);
    }
}
