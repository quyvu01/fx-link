using FxLink.Entities;
using FxLink.EntityFramework.Extensions;
using FxLink.EntityFramework.Outbox.Repositories;
using FxLink.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.EntityFramework;

// The first tests on a real PostgreSQL: they prove the container, the model and the provider work together, and that the
// database (not the application) numbers the outbox, which the in-order dispatch depends on and SQLite cannot do.
[Trait("Database", "Postgres")]
public class PostgresFoundationTests
{
    private sealed class OutboxDbContext(DbContextOptions<OutboxDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddOutboxMessageEntity();
            modelBuilder.AddInboxRecordEntity();
            base.OnModelCreating(modelBuilder);
        }
    }

    private static async Task<OutboxDbContext> NewContextAsync()
    {
        var connectionString = await PostgresDatabase.CreateDatabaseAsync();
        var context = new OutboxDbContext(new DbContextOptionsBuilder<OutboxDbContext>()
            .UseNpgsql(connectionString).Options);
        await context.Database.EnsureCreatedAsync();
        return context;
    }

    private static OutboxMessage Message(Guid partitionKey) => new()
    {
        PartitionKey = partitionKey,
        MessageType = "Test.Message",
        Payload = "{}",
        SerializedHeaders = "{}"
    };

    [Fact]
    public async Task The_database_numbers_outbox_messages_in_the_order_they_were_saved()
    {
        await using var context = await NewContextAsync();
        var store = new EfOutboxStore(context);
        var partition = Guid.NewGuid();

        foreach (var _ in Enumerable.Range(0, 3))
        {
            await store.EnqueueAsync(Message(partition));
            await context.SaveChangesAsync();
        }

        var sequences = await context.Set<OutboxMessage>().OrderBy(m => m.Sequence).Select(m => m.Sequence)
            .ToListAsync();
        sequences.ShouldBe(sequences.Order().ToList());
        sequences.Distinct().Count().ShouldBe(3);
        sequences.ShouldAllBe(s => s > 0);
    }

    [Fact]
    public async Task Each_test_gets_a_database_of_its_own()
    {
        await using var first = await NewContextAsync();
        await using var second = await NewContextAsync();
        await new EfOutboxStore(first).EnqueueAsync(Message(Guid.NewGuid()));
        await first.SaveChangesAsync();

        (await first.Set<OutboxMessage>().CountAsync()).ShouldBe(1);
        (await second.Set<OutboxMessage>().CountAsync()).ShouldBe(0);
    }
}
