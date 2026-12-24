using FxLink.Supervision;
using Shouldly;
using Xunit;

namespace FxLink.Tests.Supervision;

public class BrokerConnectionMonitorTests
{
    private static readonly Func<Exception, bool> InvalidOperationIsAnOutage = ex => ex is InvalidOperationException;

    [Fact]
    public void Nothing_reported_yet_is_unknown_and_not_disconnected()
    {
        var monitor = new BrokerConnectionMonitor();

        monitor.State.ShouldBe(BrokerConnectionState.Unknown);
        monitor.LastFailure.ShouldBeNull();
    }

    [Fact]
    public void Disconnected_keeps_the_reason_and_connected_clears_it()
    {
        var monitor = new BrokerConnectionMonitor();
        var reason = new InvalidOperationException("down");

        monitor.ReportDisconnected(reason);
        monitor.State.ShouldBe(BrokerConnectionState.Disconnected);
        monitor.LastFailure.ShouldBeSameAs(reason);

        monitor.ReportConnected();
        monitor.State.ShouldBe(BrokerConnectionState.Connected);
        monitor.LastFailure.ShouldBeNull();
    }

    [Fact]
    public void Changed_is_raised_once_per_change_and_not_for_a_repeated_report()
    {
        var monitor = new BrokerConnectionMonitor();
        var changes = new List<(BrokerConnectionState Previous, BrokerConnectionState Current)>();
        monitor.Changed += (_, e) => changes.Add((e.Previous, e.Current));

        monitor.ReportConnected();
        monitor.ReportConnected();
        monitor.ReportDisconnected(new InvalidOperationException());
        monitor.ReportDisconnected(new InvalidOperationException());
        monitor.ReportConnected();

        changes.ShouldBe([
            (BrokerConnectionState.Unknown, BrokerConnectionState.Connected),
            (BrokerConnectionState.Connected, BrokerConnectionState.Disconnected),
            (BrokerConnectionState.Disconnected, BrokerConnectionState.Connected)
        ]);
    }

    [Fact]
    public async Task A_send_that_goes_through_reports_connected()
    {
        var monitor = new BrokerConnectionMonitor();
        monitor.ReportDisconnected(new InvalidOperationException());

        await monitor.RunAsync(() => Task.CompletedTask, InvalidOperationIsAnOutage);

        monitor.State.ShouldBe(BrokerConnectionState.Connected);
    }

    [Fact]
    public async Task A_failure_the_transport_recognises_becomes_one_exception_type_with_the_original_inside()
    {
        var monitor = new BrokerConnectionMonitor();
        var original = new InvalidOperationException("socket closed");

        var thrown = await Should.ThrowAsync<BrokerUnavailableException>(
            monitor.RunAsync(() => throw original, InvalidOperationIsAnOutage));

        thrown.InnerException.ShouldBeSameAs(original);
        monitor.State.ShouldBe(BrokerConnectionState.Disconnected);
        monitor.LastFailure.ShouldBeSameAs(original);
    }

    [Fact]
    public async Task Any_other_failure_passes_through_and_says_nothing_about_the_broker()
    {
        var monitor = new BrokerConnectionMonitor();
        monitor.ReportConnected();

        await Should.ThrowAsync<FormatException>(monitor.RunAsync(() => throw new FormatException(),
            InvalidOperationIsAnOutage));

        monitor.State.ShouldBe(BrokerConnectionState.Connected);
    }

    [Fact]
    public async Task A_result_is_returned_and_the_monitor_may_be_absent()
    {
        IBrokerConnectionMonitor none = null;

        (await none.RunAsync(() => Task.FromResult(42), InvalidOperationIsAnOutage)).ShouldBe(42);
        await Should.ThrowAsync<BrokerUnavailableException>(
            none.RunAsync(() => throw new InvalidOperationException(), InvalidOperationIsAnOutage));
    }
}
