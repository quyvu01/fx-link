using FxLink.Abstractions;
using FxLink.Contexts;
using Observers.Contracts;

namespace Observers.Consumers;

public sealed class OrderCreatedConsumer(ILogger<OrderCreatedConsumer> logger) : IConsumer<IOrderCreated>
{
    public Task ConsumeAsync(IConsumeContext<IOrderCreated> context, CancellationToken token = default)
    {
        logger.LogInformation("OrderCreated: {@OrderName}", context.Message.Name);
        return Task.CompletedTask;
    }
}