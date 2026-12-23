using FxLink.Abstractions;
using FxLink.Contexts;
using PubSub.Contracts;

namespace PubSub.Email;

// Each consumer type has a queue of its own, bound to the exchange of OrderPlaced: this service and
// PubSub.Analytics both get every order, and neither takes a message from the other.
public sealed class SendReceiptConsumer(ILogger<SendReceiptConsumer> logger) : IConsumer<OrderPlaced>
{
    public Task ConsumeAsync(IConsumeContext<OrderPlaced> context, CancellationToken token = default)
    {
        var order = context.Message;
        logger.LogInformation("[Email] Receipt of {Total} sent to {Customer} for order {OrderId}", order.Total,
            order.Customer, order.OrderId);
        return Task.CompletedTask;
    }
}
