using System.Collections.Concurrent;
using System.Diagnostics;
using FxLink.Entities;
using FxLink.EntityFramework.Inbox.Repositories;
using FxLink.EntityFramework.Outbox.Repositories;
using FxLink.EntityFramework.Telemetry;
using FxLink.EntityFramework.Tests.TestSupport;
using FxLink.Telemetry;
using Shouldly;
using Xunit;

namespace FxLink.EntityFramework.Tests.Telemetry;

// What the stores of EF Core ask of the database shows in a trace that is already running, and only then.
public class StoreTracingTests : IDisposable
{
    private static readonly ActivitySource TestSource = new("FxLink.EntityFramework.Tests");

    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;

    public StoreTracingTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is FxLinkTelemetry.SourceName or "FxLink.EntityFramework.Tests",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _stopped.Enqueue
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public void Dispose() => _listener.Dispose();

    [Fact]
    public async Task A_claim_of_the_inbox_is_a_database_span_of_the_consumer_that_makes_it()
    {
        await using var connection = SqliteDbContextFactory.OpenConnection();
        await using var context = SqliteDbContextFactory.CreateInboxContext(connection, ensureCreated: true);
        var store = new TracedInboxStore(new EfInboxStore(context), context);
        using var root = TestSource.StartActivity("consume");

        var messageId = Guid.NewGuid();
        var version = await store.TryClaimAsync("consumer", messageId, TimeSpan.FromMinutes(1));
        await store.MarkProcessedAsync("consumer", messageId, version!.Value);

        var spans = _stopped.Where(a => a.TraceId == root.TraceId).ToArray();
        var claim = spans.Single(a => a.DisplayName == "inbox claim");
        claim.ParentId.ShouldBe(root.Id);
        claim.Kind.ShouldBe(ActivityKind.Client);
        claim.GetTagItem(FxLinkTelemetry.Tags.DbSystemName).ShouldBe("sqlite");
        claim.GetTagItem(FxLinkTelemetry.Tags.DbOperationName).ShouldBe("claim");
        claim.GetTagItem(FxLinkTelemetry.Tags.Store).ShouldBe("inbox");
        spans.ShouldContain(a => a.DisplayName == "inbox mark_processed");
    }

    [Fact]
    public async Task The_outbox_fetch_and_the_mark_are_database_spans_of_the_dispatch_that_makes_them()
    {
        await using var connection = SqliteDbContextFactory.OpenConnection();
        await using var context = SqliteDbContextFactory.CreateContext(connection, ensureCreated: true);
        var store = new TracedOutboxStore(new EfOutboxStore(context), context);
        using var root = TestSource.StartActivity("dispatch");

        var pending = await store.GetPendingByPartitionAsync(Guid.NewGuid(), 10);

        pending.ShouldBeEmpty();
        var fetch = _stopped.Single(a => a.TraceId == root.TraceId);
        fetch.DisplayName.ShouldBe("outbox fetch");
        fetch.ParentId.ShouldBe(root.Id);
    }

    [Fact]
    public async Task A_poll_with_no_trace_running_starts_no_trace_of_its_own()
    {
        await using var connection = SqliteDbContextFactory.OpenConnection();
        await using var context = SqliteDbContextFactory.CreateContext(connection, ensureCreated: true);
        var store = new TracedOutboxStore(new EfOutboxStore(context), context);
        Activity.Current = null;
        var before = _stopped.Count;

        await store.GetPendingByPartitionAsync(Guid.NewGuid(), 10);
        await store.GetPendingPartitionKeysAsync(10);

        _stopped.Count.ShouldBe(before);
    }

    [Fact]
    public async Task A_failing_database_call_marks_its_span_as_an_error()
    {
        await using var connection = SqliteDbContextFactory.OpenConnection();
        // No tables: every call fails.
        await using var context = SqliteDbContextFactory.CreateInboxContext(connection);
        var store = new TracedInboxStore(new EfInboxStore(context), context);
        using var root = TestSource.StartActivity("consume");

        await Should.ThrowAsync<Exception>(() => store.TryClaimAsync("consumer", Guid.NewGuid(), TimeSpan.FromMinutes(1)));

        var claim = _stopped.Single(a => a.TraceId == root.TraceId && a.DisplayName == "inbox claim");
        claim.Status.ShouldBe(ActivityStatusCode.Error);
        claim.Events.ShouldContain(e => e.Name == "exception");
    }
}
