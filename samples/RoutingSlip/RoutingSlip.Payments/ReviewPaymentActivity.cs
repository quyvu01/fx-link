using FxLink.Abstractions.RoutingSlip;
using FxLink.Contexts;
using RoutingSlip.Contracts;

namespace RoutingSlip.Payments;

// A step with no log: there is nothing to undo, so it implements the one-type-argument interface.
public sealed class ReviewPaymentActivity(ILogger<ReviewPaymentActivity> logger) : IExecuteActivity<ReviewPaymentArgs>
{
    public Task<IExecuteResult> ExecuteAsync(IExecuteContext<ReviewPaymentArgs> context,
        CancellationToken token = default)
    {
        logger.LogInformation("[Payments] Reviewed the {Amount} charge of order {OrderId}: approved",
            context.Argument.Amount, context.Argument.OrderId);
        return Task.FromResult(context.Completed());
    }
}
