using FxLink.EntityFramework.Extensions;
using Microsoft.EntityFrameworkCore;

namespace OutboxInbox.Billing;

public sealed class Invoice
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public decimal Amount { get; set; }
}

public sealed class BillingDbContext(DbContextOptions<BillingDbContext> options) : DbContext(options)
{
    public DbSet<Invoice> Invoices { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // The inbox remembers which messages each consumer has handled, in the same database as the invoices.
        modelBuilder.AddInboxRecordEntity();
        base.OnModelCreating(modelBuilder);
    }
}
