using FxLink.Statics;
using Shouldly;
using Xunit;

namespace FxLink.Tests.Statics;

public class MonotonicIdTests
{
    [Fact]
    public void Ids_made_one_after_another_compare_in_the_order_they_were_made()
    {
        // Far more than fit in one millisecond, so the counter (and its overflow into the next millisecond) is used.
        var ids = Enumerable.Range(0, 20_000).Select(_ => MonotonicId.New()).ToList();

        ids.ShouldBe(ids.OrderBy(x => x).ToList());
        ids.Distinct().Count().ShouldBe(ids.Count);
    }

    [Fact]
    public void Ids_made_from_several_threads_are_distinct_and_each_threads_ids_stay_in_order()
    {
        var perThread = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            Enumerable.Range(0, 5_000).Select(_ => MonotonicId.New()).ToList())).ToArray();
        Task.WaitAll(perThread);

        foreach (var ids in perThread.Select(t => t.Result)) ids.ShouldBe(ids.OrderBy(x => x).ToList());
        perThread.SelectMany(t => t.Result).Distinct().Count().ShouldBe(40_000);
    }

    [Fact]
    public void An_id_is_a_version_7_guid()
    {
        MonotonicId.New().ToString()[14].ShouldBe('7');
    }
}
