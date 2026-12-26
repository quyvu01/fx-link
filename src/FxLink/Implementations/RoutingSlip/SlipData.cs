using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;

namespace FxLink.Implementations.RoutingSlip;

// Everything read off the incoming message that every step of a delivery needs, built once when it arrives.
internal sealed record SlipData(
    IReadOnlyCollection<ItineraryStep> RemainingItineraries,
    IReadOnlyCollection<ActivityLogEntry> ActivityLogs,
    IHeaders Variables,
    IConsumeContext Context,
    Guid TrackingNumber,
    RoutingSlipSubscription Subscription)
{
    internal static SlipData Of<TMessage>(IConsumeContext<RoutingSlipMessageWrapped<TMessage>> context)
        where TMessage : class
    {
        var wrapped = context.Message;
        // A message sent by an older version, or by another producer, can leave any of these out.
        return new SlipData(
            [.. wrapped.RemainingItineraries ?? []],
            wrapped.ActivityLogs ?? [],
            wrapped.Variables ?? new HeaderBag(),
            new ConsumeContext<TMessage>(wrapped.Message, context, context.RequesterId),
            context.Headers.Get<Guid>(RoutingSlipHeaders.TrackingNumberKey),
            context.Headers.Get<RoutingSlipSubscription>(RoutingSlipHeaders.SubscriptionKey));
    }
}
