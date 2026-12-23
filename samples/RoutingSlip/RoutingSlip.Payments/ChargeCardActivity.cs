using FxLink.Abstractions.RoutingSlip;
using FxLink.Contexts;
using RoutingSlip.Contracts;

namespace RoutingSlip.Payments;

public sealed class ChargeCardActivity(ILogger<ChargeCardActivity> logger)
    : IExecuteActivity<ChargeCardArgs, ChargeCardLog>
{
    private const decimal ReviewAbove = 1000m;

    public Task<IExecuteResult<ChargeCardLog>> ExecuteAsync(IExecuteContext<ChargeCardArgs, ChargeCardLog> context,
        CancellationToken token = default)
    {
        var args = context.Argument;
        if (args.Decline)
        {
            logger.LogWarning("[Payments] Card declined for order {OrderId}", args.OrderId);

            // A fault stops the slip and compensates the steps that completed before this one.
            return Task.FromResult(context.Fault(new InvalidOperationException("The card was declined.")));
        }

        var log = new ChargeCardLog { PaymentId = Guid.NewGuid(), Amount = args.Amount };
        logger.LogInformation("[Payments] Charged {Amount} for order {OrderId} (payment {PaymentId})", args.Amount,
            args.OrderId, log.PaymentId);

        if (args.Amount <= ReviewAbove) return Task.FromResult(context.Completed(log));

        // A big charge changes the itinerary while the slip runs: a review goes in front of the steps that were left.
        // This step still counts as completed, so it is compensated if something after it fails.
        logger.LogInformation("[Payments] {Amount} is above {Limit}: adding a review step", args.Amount, ReviewAbove);
        return Task.FromResult(context.ReviseItinerary(log, itinerary => itinerary
            .AddActivity(new ReviewPaymentArgs { OrderId = args.OrderId, Amount = args.Amount })
            .AddActivitiesFromSourceItinerary()));
    }

    public Task<ICompensatedResult> CompensateAsync(ICompensateContext<ChargeCardLog> context,
        CancellationToken token = default)
    {
        logger.LogWarning("[Payments] Refunded {Amount} (payment {PaymentId}): a later step failed", context.Log.Amount,
            context.Log.PaymentId);
        return Task.FromResult(context.Compensated());
    }
}
