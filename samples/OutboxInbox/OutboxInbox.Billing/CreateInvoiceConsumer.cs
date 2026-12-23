using FxLink.Abstractions;
using FxLink.Contexts;
using OutboxInbox.Contracts;

namespace OutboxInbox.Billing;

public sealed class CreateInvoiceConsumer(BillingDbContext db, ILogger<CreateInvoiceConsumer> logger)
    : IConsumer<OrderPlaced>
{
    public async Task ConsumeAsync(IConsumeContext<OrderPlaced> context, CancellationToken token = default)
    {
        var order = context.Message;

        // The inbox has already made sure this message is not handled twice, so no "does the invoice exist" check.
        db.Invoices.Add(new Invoice { Id = Guid.NewGuid(), OrderId = order.OrderId, Amount = order.Total });
        await db.SaveChangesAsync(token);

        logger.LogInformation("[Billing] Invoice of {Amount} created for order {OrderId}", order.Total, order.OrderId);
    }
}
