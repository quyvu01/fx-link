using FxLink.Entities;
using FxLink.EntityFramework.Extensions;
using Microsoft.EntityFrameworkCore;

namespace OutboxInbox.Orders;

public sealed class Order
{
    public Guid Id { get; set; }
    public string Customer { get; set; }
    public decimal Total { get; set; }
}

public sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // The outbox is a table of your own database: the messages are written by the same SaveChanges as the order.
        modelBuilder.AddOutboxMessageEntity();

        // SQLite has no identity column for OutboxMessage.Sequence, so the application assigns it (see the class).
        modelBuilder.Entity<OutboxMessage>().Property(m => m.Sequence).HasValueGenerator<SqliteSequenceGenerator>();
        base.OnModelCreating(modelBuilder);
    }
}
