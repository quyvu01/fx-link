using System.Text.Json;
using FxLink.Configurators;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Entities;
using FxLink.Serialization;

namespace FxLink.Extensions;

public static class RoutingSlipBuilderExtensions
{
    extension(IRoutingSlipBuilder builder)
    {
        public IRoutingSlipBuilder AddActivity(Uri uri, object arguments)
        {
            ArgumentNullException.ThrowIfNull(uri);
            ArgumentNullException.ThrowIfNull(arguments);
            var json = JsonSerializer.Serialize(arguments, MessagingConstants.JsonSerializerOptions);
            return builder.AddActivity(new DynamicRoutingMessage(uri.ToString(), json));
        }

        /// <summary>
        /// Adds a step whose arguments are made from <paramref name="arguments"/>, an anonymous object or any object whose
        /// properties have the names of the arguments' (a reflection copy of the properties that have the same name).
        /// </summary>
        public IRoutingSlipBuilder AddActivity<TArguments>(object arguments)
            where TArguments : class => builder.AddActivity(MessageContractActivator.CreateFrom<TArguments>(arguments));
    }

    extension(IItineraryBuilder builder)
    {
        /// <summary>
        /// Adds a step whose arguments are made from <paramref name="arguments"/>, an anonymous object or any object whose
        /// properties have the names of the arguments' (a reflection copy of the properties that have the same name).
        /// </summary>
        public IItineraryBuilder AddActivity<TArguments>(object arguments)
            where TArguments : class => builder.AddActivity(MessageContractActivator.CreateFrom<TArguments>(arguments));

        /// <summary>Adds a step that is sent to <paramref name="endpoint"/>, with <paramref name="arguments"/> as they are.</summary>
        /// <exception cref="ArgumentNullException"><paramref name="endpoint"/> or <paramref name="arguments"/> is null.</exception>
        public IItineraryBuilder AddActivity(Uri endpoint, object arguments)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            ArgumentNullException.ThrowIfNull(arguments);
            var json = JsonSerializer.Serialize(arguments, MessagingConstants.JsonSerializerOptions);
            return builder.AddActivity(new DynamicRoutingMessage(endpoint.ToString(), json));
        }
    }
}