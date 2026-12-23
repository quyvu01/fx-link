using FxLink.Abstractions.RoutingSlip;

namespace FxLink.Entities;

public record ItineraryStep(string AssemblyQualifiedName, string Json) : IItineraryStep;