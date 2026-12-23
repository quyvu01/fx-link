using FxLink.Abstractions.RoutingSlip;

namespace FxLink.Entities;

public sealed record ItineraryStep(string AssemblyQualifiedName, string Json) : IItineraryStep;