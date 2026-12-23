using FxLink.Abstractions;
using FxLink.Contexts;
using PubSub.Contracts;

namespace PubSub.Analytics;

public sealed class RecordSaleConsumer(ILogger<RecordSaleConsumer> logger) : IConsumer<OrderPlaced>
{
    public Task ConsumeAsync(IConsumeContext<OrderPlaced> context, CancellationToken token = default)
    {
        logger.LogInformation("[Analytics] Sale of {Total} recorded for order {OrderId}", context.Message.Total,
            context.Message.OrderId);
        return Task.CompletedTask;
    }
}
