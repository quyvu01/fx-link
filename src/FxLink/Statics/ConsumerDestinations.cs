using FxLink.Abstractions;
using FxLink.Entities;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;

namespace FxLink.Statics;

/// <summary>
/// Where one consumer listens for one message type, for the transports to build their topology from. Null means the
/// ordinary exchange/subject/topic of the message type: it is what every message type that is not addressed uses.
/// </summary>
internal static class ConsumerDestinations
{
    /// <returns>The normalized destination (see <see cref="DestinationName"/>), or null.</returns>
    internal static string Of(IServiceProvider services, Type consumerType, Type messageType)
    {
        // An activity registered for a Uri (AddActivity(uri)) listens for the steps addressed to it.
        if (IsAddressedStep(messageType))
        {
            var registered = services.GetService<IDynamicActivityRegistry>()?.GetDestination(consumerType);
            return registered is null ? null : DestinationName.Normalize(registered);
        }

        return null;
    }

    /// <summary>True for the wire type of a Uri-addressed step, wrapped with the state of its routing slip or not.</summary>
    internal static bool IsAddressedStep(Type messageType) =>
        messageType == typeof(DynamicRoutingMessage) ||
        messageType == typeof(RoutingSlipMessageWrapped<DynamicRoutingMessage>);
}
