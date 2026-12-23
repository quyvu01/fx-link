using FxLink.Abstractions;
using FxLink.Contexts;
using StateMachine.Contracts;

namespace StateMachine.Warehouse;

// Answers the reservation's request. Two skus drive the other outcomes of the state machine:
//   "OUT_OF_STOCK" -> answers InStock = false (the reservation is cancelled)
//   "SILENT"       -> never answers (the request times out, and the reservation is cancelled)
public sealed class CheckWarehouseStockConsumer(ILogger<CheckWarehouseStockConsumer> logger)
    : IConsumer<CheckWarehouseStock>
{
    public async Task ConsumeAsync(IConsumeContext<CheckWarehouseStock> context, CancellationToken token = default)
    {
        var request = context.Message;
        logger.LogInformation("[Warehouse] Checking {Sku} for order {OrderId}", request.Sku, request.OrderId);
        if (string.Equals(request.Sku, "SILENT", StringComparison.OrdinalIgnoreCase)) return;

        await context.ResponseAsync(new WarehouseStockChecked
        {
            OrderId = request.OrderId,
            InStock = !string.Equals(request.Sku, "OUT_OF_STOCK", StringComparison.OrdinalIgnoreCase)
        }, token);
    }
}
