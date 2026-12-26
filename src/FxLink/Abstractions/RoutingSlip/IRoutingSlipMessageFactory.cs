using FxLink.Entities;

namespace FxLink.Abstractions.RoutingSlip;

internal interface IRoutingSlipMessageFactory<TMessage> where TMessage : class
{
    /// <summary>A new wrapped message for the step. Nothing is kept: every call is for one delivery.</summary>
    RoutingSlipMessageWrapped<TMessage> Create(ItineraryStep itineraryStep);
}
