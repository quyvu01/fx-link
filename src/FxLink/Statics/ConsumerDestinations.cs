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
        if (messageType == typeof(DynamicRoutingMessage))
        {
            var registered = services.GetService<IDynamicActivityRegistry>()?.GetDestination(consumerType);
            return registered is null ? null : DestinationName.Normalize(registered);
        }

        if (!typeof(IDestinationMessage).IsAssignableFrom(messageType)) return null;

        var resolver = (IConsumerConfiguratorResolver)services
            .GetRequiredService(typeof(IConsumerConfiguratorResolver<>).MakeGenericType(consumerType));
        return resolver.Resolve<IConsumerDestinationOption>(messageType)?.Destination;
    }
}
