using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Registries;
using Pipeline.Contracts;

namespace Pipeline.Worker;

// Receives messages in groups instead of one by one.
public sealed class StockBatchConsumer(ILogger<StockBatchConsumer> logger) : IConsumer<IBatch<IStockCounted>>
{
    public Task ConsumeAsync(IConsumeContext<IBatch<IStockCounted>> context, CancellationToken token = default)
    {
        var counts = context.Message.Select(m => m.Message).ToList();
        logger.LogInformation("[Stock] Batch of {Count}: {Sku} total {Total}", counts.Count,
            string.Join(",", counts.Select(c => c.Sku).Distinct()), counts.Sum(c => c.Quantity));
        return Task.CompletedTask;
    }
}

public sealed class StockBatchConsumerDefinition : ConsumerDefinition<StockBatchConsumer>
{
    public override void Configure(IConsumerConfigurator<StockBatchConsumer> options) =>
        options.UseBatching<IStockCounted>(batch => batch
            .GroupBy(x => x.Message.Sku) // one batch per sku
            .SetMessageLimit(3) // handed over when three have arrived...
            .SetTimeLimit(TimeSpan.FromSeconds(5))); // ...or five seconds after the first
}
