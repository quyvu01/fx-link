using System.Text.Json;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;
using Microsoft.Extensions.Logging;

namespace FxLink.Implementations.RoutingSlip;

// What an event says besides its kind. Everything is optional: only the events it fits fill it in.
internal readonly record struct RoutingSlipEventDetails(
    Type ActivityType = null,
    object Argument = null,
    string LogJson = null,
    Exception Exception = null,
    IReadOnlyList<string> SkippedSteps = null,
    IReadOnlyList<string> PreviousSteps = null,
    IReadOnlyList<string> NewSteps = null);

// Tells the subscription of a slip (if it has one and wants this kind) what just happened. It is called before the slip
// moves on: a retry of the delivery can send the same event again, but a slip that moved on can never be missing its
// event. A failure to publish is logged and never touches the slip itself.
internal sealed class RoutingSlipEventPublisher(
    IRoutingSlipPublisher<RoutingSlipEvent> publisher,
    ILogger<RoutingSlipEventPublisher> logger)
{
    internal async Task PublishAsync(SlipData slip, RoutingSlipEventKind kind, RoutingSlipEventDetails details = default,
        CancellationToken token = default)
    {
        if (slip.Subscription is not { } subscription || (subscription.Events & kind) == 0) return;
        try
        {
            var argument = details.Argument;
            var routingSlipEvent = new RoutingSlipEvent(slip.TrackingNumber, kind, DateTime.UtcNow,
                details.ActivityType?.Name,
                slip.Variables?.ToDictionary(variable => variable.Key, variable => variable.Value),
                argument is null
                    ? null
                    : JsonSerializer.Serialize(argument, argument.GetType(), MessagingConstants.JsonSerializerOptions),
                details.LogJson, details.Exception?.Message, details.SkippedSteps, details.PreviousSteps,
                details.NewSteps);

            // Its own headers, not the slip's: the itinerary and the activity log are not for the subscriber.
            if (publisher is IInternalContext internalContext)
                internalContext.SetContext(new RoutingSlipContext(new HeaderBag(), slip.Context.CorrelationId));
            await publisher.PublishAsync(routingSlipEvent, token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "[RoutingSlipConsumer] Could not publish the {Kind} event of routing slip {TrackingNumber}.", kind,
                slip.TrackingNumber);
        }
    }
}
