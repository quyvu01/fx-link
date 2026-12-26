using FxLink.Abstractions.RoutingSlip;
using FxLink.Exceptions;

namespace FxLink.Entities;

public sealed record ItineraryStep(string AssemblyQualifiedName, string Json) : IItineraryStep
{
    internal Type ItineraryStepType { get; } = Type.GetType(AssemblyQualifiedName) ??
                                               throw new RoutingSlipException.UnknownArgumentType(
                                                   AssemblyQualifiedName);
}