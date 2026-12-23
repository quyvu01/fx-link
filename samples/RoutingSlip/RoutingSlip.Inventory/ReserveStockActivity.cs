using FxLink.Abstractions.RoutingSlip;
using FxLink.Contexts;
using RoutingSlip.Contracts;

namespace RoutingSlip.Inventory;

public sealed class ReserveStockActivity(ILogger<ReserveStockActivity> logger)
    : IExecuteActivity<ReserveStockArgs, ReserveStockLog>
{
    public Task<IExecuteResult<ReserveStockLog>> ExecuteAsync(IExecuteContext<ReserveStockArgs, ReserveStockLog> context,
        CancellationToken token = default)
    {
        var args = context.Argument;
        if (args.Scenario == OrderScenario.Terminate)
        {
            // Ends the slip on purpose: not a fault, so nothing is compensated, and the steps after this one are
            // skipped. Here it stands for a sku that is not sold anymore.
            logger.LogInformation("[Inventory] {Sku} is not sold anymore: ending the slip of order {OrderId}",
                args.Sku, args.OrderId);
            return Task.FromResult(context.Terminate());
        }

        var log = new ReserveStockLog { ReservationId = Guid.NewGuid(), Sku = args.Sku, Quantity = args.Quantity };
        logger.LogInformation("[Inventory] Reserved {Quantity} x {Sku} for order {OrderId} (reservation {ReservationId})",
            args.Quantity, args.Sku, args.OrderId, log.ReservationId);

        // Completed(log): the log is kept by the slip, for the compensation below.
        return Task.FromResult(context.Completed(log));
    }

    public Task<ICompensatedResult> CompensateAsync(ICompensateContext<ReserveStockLog> context,
        CancellationToken token = default)
    {
        logger.LogWarning("[Inventory] Released reservation {ReservationId} ({Quantity} x {Sku}): a later step failed",
            context.Log.ReservationId, context.Log.Quantity, context.Log.Sku);
        return Task.FromResult(context.Compensated());
    }
}
