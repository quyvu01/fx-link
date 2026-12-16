using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Entities;

namespace Order.Consumers;

// Receives the events of the routing slips that subscribed with queue:reverse-inventory-subscription
// (see TestOrderConsumer and RoutingSlipEventsDefinition).
public sealed class RoutingSlipEventsConsumer(ILogger<RoutingSlipEventsConsumer> logger) : IConsumer<RoutingSlipEvent>
{
    public Task ConsumeAsync(IConsumeContext<RoutingSlipEvent> context, CancellationToken token = default)
    {
        var e = context.Message;
        logger.LogInformation(
            "[RoutingSlipEvents] slip {TrackingNumber}: {Kind} {Activity} {Exception} (destination {Destination})",
            e.TrackingNumber, e.Kind, e.ActivityName, e.ExceptionMessage, e.Destination);
        return Task.CompletedTask;
    }
}
