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
        base.OnModelCreating(modelBuilder);
    }
}
