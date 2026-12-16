using FxLink.Entities;
using Xunit;

namespace FxLink.Tests.Entities;

public class RoutingSlipEventKindTests
{
    private static readonly RoutingSlipEventKind[] Singles = Enum.GetValues<RoutingSlipEventKind>()
        .Where(k => k is not (RoutingSlipEventKind.None or RoutingSlipEventKind.All))
        .ToArray();

    [Fact]
    public void Every_single_kind_is_exactly_one_bit() =>
        Assert.All(Singles, k => Assert.Equal(1, int.PopCount((int)k)));

    [Fact]
    public void All_is_the_union_of_every_single_kind() =>
        Assert.Equal(RoutingSlipEventKind.All, Singles.Aggregate(RoutingSlipEventKind.None, (a, k) => a | k));

    [Fact]
    public void All_selects_every_kind() =>
        Assert.All(Singles, k => Assert.True((RoutingSlipEventKind.All & k) != 0));

    [Fact]
    public void None_selects_nothing() =>
        Assert.All(Singles, k => Assert.True((RoutingSlipEventKind.None & k) == 0));

    [Fact]
    public void Combined_kinds_select_only_what_was_combined()
    {
        var wanted = RoutingSlipEventKind.Completed | RoutingSlipEventKind.ActivityFaulted;
        Assert.True((wanted & RoutingSlipEventKind.Completed) != 0);
        Assert.True((wanted & RoutingSlipEventKind.ActivityFaulted) != 0);
        Assert.True((wanted & RoutingSlipEventKind.Faulted) == 0);
    }
}
