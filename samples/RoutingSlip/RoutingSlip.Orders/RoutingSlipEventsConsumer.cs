using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Entities;

namespace RoutingSlip.Orders;

// Every consumer of RoutingSlipEvent receives the events of the slips that subscribed (AddSubscription).
public sealed class RoutingSlipEventsConsumer(ILogger<RoutingSlipEventsConsumer> logger) : IConsumer<RoutingSlipEvent>
{
    public Task ConsumeAsync(IConsumeContext<RoutingSlipEvent> context, CancellationToken token = default)
    {
        var e = context.Message;
        switch (e.Kind)
        {
            case RoutingSlipEventKind.ActivityFaulted:
                logger.LogWarning("[Orders] Slip {Tracking}: {Activity} faulted: {Reason}", e.TrackingNumber,
                    e.ActivityName, e.ExceptionMessage);
                break;
            case RoutingSlipEventKind.Terminated:
                logger.LogInformation("[Orders] Slip {Tracking} terminated, skipped: {Skipped}", e.TrackingNumber,
                    string.Join(", ", e.SkippedSteps));
                break;
            case RoutingSlipEventKind.Revised:
                logger.LogInformation("[Orders] Slip {Tracking} revised: {Previous} -> {New}", e.TrackingNumber,
                    string.Join(", ", e.PreviousSteps), string.Join(", ", e.NewSteps));
                break;
            default:
                logger.LogInformation("[Orders] Slip {Tracking}: {Kind} {Activity}", e.TrackingNumber, e.Kind,
                    e.ActivityName);
                break;
        }

        return Task.CompletedTask;
    }
}
