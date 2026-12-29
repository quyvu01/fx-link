using System.Text.Json;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Configurators;
using FxLink.Entities;

namespace FxLink.Implementations.RoutingSlip;

internal abstract class RoutingSlipMessageFactory
{
    internal abstract RoutingSlipMessageWrapped CreateWrapped(ItineraryStep itineraryStep);
}

// Holds no state, so one instance can serve every delivery at the same time.
internal sealed class RoutingSlipMessageFactory<TMessage> : RoutingSlipMessageFactory,
    IRoutingSlipMessageFactory<TMessage> where TMessage : class
{
    internal override RoutingSlipMessageWrapped CreateWrapped(ItineraryStep itineraryStep) => Create(itineraryStep);

    // A new wrapped message for the step. Nothing is kept: every call is for one delivery.
    private static RoutingSlipMessageWrapped<TMessage> Create(ItineraryStep itineraryStep)
    {
        var message = JsonSerializer.Deserialize(itineraryStep.Json, itineraryStep.ItineraryStepType,
            MessagingConstants.JsonSerializerOptions);
        return new RoutingSlipMessageWrapped<TMessage> { Message = (TMessage)message };
    }
}