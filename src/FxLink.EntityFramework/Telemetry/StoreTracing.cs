using FxLink.Abstractions;
using FxLink.Entities;
using FxLink.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace FxLink.EntityFramework.Telemetry;

internal static class StoreTracing
{
    internal const string Outbox = "outbox";
    internal const string Inbox = "inbox";
    internal const string StateMachine = "state_machine";

    // The values of db.system.name of OpenTelemetry for the providers of EF Core; any other is named as EF Core names it.
    internal static string DbSystemOf(DbContext dbContext)
    {
        var provider = dbContext.Database.ProviderName;
        return provider switch
        {
            null => null,
            _ when provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) => "postgresql",
            _ when provider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) => "sqlite",
            _ when provider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase) => "microsoft.sql_server",
            _ when provider.Contains("MySql", StringComparison.OrdinalIgnoreCase) => "mysql",
            _ when provider.Contains("Oracle", StringComparison.OrdinalIgnoreCase) => "oracle.db",
            _ when provider.Contains("Cosmos", StringComparison.OrdinalIgnoreCase) => "azure.cosmosdb",
            _ when provider.Contains("InMemory", StringComparison.OrdinalIgnoreCase) => "inmemory",
            _ => provider
        };
    }

    internal static async Task<T> RunAsync<T>(string store, string operation, DbContext dbContext, Func<Task<T>> action)
    {
        using var activity = StoreTelemetry.Start(store, operation, DbSystemOf(dbContext));
        try
        {
            return await action();
        }
        catch (Exception ex)
        {
            activity.RecordException(ex);
            throw;
        }
    }

    internal static async Task RunAsync(string store, string operation, DbContext dbContext, Func<Task> action)
    {
        using var activity = StoreTelemetry.Start(store, operation, DbSystemOf(dbContext));
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            activity.RecordException(ex);
            throw;
        }
    }
}

// The outbox store of EF Core, with a span for what it asks of the database inside a trace. Storing a message
// (EnqueueAsync) only adds to the context the consumer or the request writes through, so the publish span says it already.
internal sealed class TracedOutboxStore(IOutboxStore inner, DbContext dbContext) : IOutboxStore
{
    public Task EnqueueAsync(OutboxMessage message, CancellationToken token = default) =>
        inner.EnqueueAsync(message, token);

    public Task<IReadOnlyList<Guid>> GetPendingPartitionKeysAsync(int max, CancellationToken token = default) =>
        inner.GetPendingPartitionKeysAsync(max, token);

    public Task<IReadOnlyList<OutboxMessage>> GetPendingByPartitionAsync(Guid partitionKey, int max,
        CancellationToken token = default) => StoreTracing.RunAsync(StoreTracing.Outbox, "fetch", dbContext,
        () => inner.GetPendingByPartitionAsync(partitionKey, max, token));

    public Task<bool> MarkDispatchedAsync(Guid outboxMessageId, long leaseVersion, CancellationToken token = default) =>
        StoreTracing.RunAsync(StoreTracing.Outbox, "mark_dispatched", dbContext,
            () => inner.MarkDispatchedAsync(outboxMessageId, leaseVersion, token));

    public Task<bool> MarkFailedAsync(Guid outboxMessageId, long leaseVersion, string error,
        CancellationToken token = default) => StoreTracing.RunAsync(StoreTracing.Outbox, "mark_failed", dbContext,
        () => inner.MarkFailedAsync(outboxMessageId, leaseVersion, error, token));

    public Task<bool> MarkDeadLetteredAsync(Guid outboxMessageId, long leaseVersion, string reason,
        CancellationToken token = default) => StoreTracing.RunAsync(StoreTracing.Outbox, "mark_dead_lettered",
        dbContext, () => inner.MarkDeadLetteredAsync(outboxMessageId, leaseVersion, reason, token));

    public Task DeleteDispatchedBeforeAsync(DateTime cutoff, CancellationToken token = default) =>
        inner.DeleteDispatchedBeforeAsync(cutoff, token);
}

// The inbox store of EF Core, with a span for each step of the claim a consumer makes. Renewing the claim runs on a loop
// beside the consumer for as long as it takes, and would only repeat itself in a trace.
internal sealed class TracedInboxStore(IInboxStore inner, DbContext dbContext) : IInboxStore
{
    public Task<long?> TryClaimAsync(string consumerKey, Guid messageId, TimeSpan claimDuration,
        CancellationToken token = default) => StoreTracing.RunAsync(StoreTracing.Inbox, "claim", dbContext,
        () => inner.TryClaimAsync(consumerKey, messageId, claimDuration, token));

    public Task<long?> RenewClaimAsync(string consumerKey, Guid messageId, long claimVersion, TimeSpan claimDuration,
        CancellationToken token = default) =>
        inner.RenewClaimAsync(consumerKey, messageId, claimVersion, claimDuration, token);

    public Task<bool> MarkProcessedAsync(string consumerKey, Guid messageId, long claimVersion,
        CancellationToken token = default) => StoreTracing.RunAsync(StoreTracing.Inbox, "mark_processed", dbContext,
        () => inner.MarkProcessedAsync(consumerKey, messageId, claimVersion, token));

    public Task ReleaseClaimAsync(string consumerKey, Guid messageId, long claimVersion,
        CancellationToken token = default) => StoreTracing.RunAsync(StoreTracing.Inbox, "release", dbContext,
        () => inner.ReleaseClaimAsync(consumerKey, messageId, claimVersion, token));

    public Task DeleteProcessedBeforeAsync(DateTime cutoff, CancellationToken token = default) =>
        inner.DeleteProcessedBeforeAsync(cutoff, token);
}
