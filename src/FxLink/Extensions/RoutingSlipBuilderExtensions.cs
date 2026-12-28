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

        public IRoutingSlipBuilder AddActivity<TArguments>(object arguments)
            where TArguments : class =>
            builder.AddActivity(MessageContractActivator.CreateFrom<TArguments>(arguments));
    }
}