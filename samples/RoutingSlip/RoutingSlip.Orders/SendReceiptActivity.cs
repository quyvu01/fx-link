using FxLink.Abstractions.RoutingSlip;
using FxLink.Contexts;
using RoutingSlip.Contracts;

namespace RoutingSlip.Orders;

// Registered under a queue name (see Program.cs), so a slip can reach it with that name and an anonymous object,
// without knowing this class or SendReceiptArgs.
public sealed class SendReceiptActivity(ILogger<SendReceiptActivity> logger) : IExecuteActivity<SendReceiptArgs>
{
    public Task<IExecuteResult> ExecuteAsync(IExecuteContext<SendReceiptArgs> context,
        CancellationToken token = default)
    {
        logger.LogInformation("[Orders] Receipt of {Amount} sent for order {OrderId}", context.Argument.Amount,
            context.Argument.OrderId);
        return Task.FromResult(context.Completed());
    }
}
