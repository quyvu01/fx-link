using FxLink.Abstractions.RoutingSlip;
using FxLink.Contexts;
using RoutingSlip.Contracts;

namespace RoutingSlip.Orders;

public sealed class ConfirmOrderActivity(ILogger<ConfirmOrderActivity> logger) : IExecuteActivity<ConfirmOrderArgs>
{
    public Task<IExecuteResult> ExecuteAsync(IExecuteContext<ConfirmOrderArgs> context,
        CancellationToken token = default)
    {
        logger.LogInformation("[Orders] Order {OrderId} confirmed", context.Argument.OrderId);
        return Task.FromResult(context.Completed());
    }
}
