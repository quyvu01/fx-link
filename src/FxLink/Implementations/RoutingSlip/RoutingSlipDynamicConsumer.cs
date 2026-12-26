using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Exceptions;
using FxLink.Registries;
using FxLink.Wrappers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FxLink.Implementations.RoutingSlip;

// A step addressed to a Uri. The sender has no reference to the argument type of the activity, so the step travels as
// a DynamicRoutingMessage and the argument type is the one the activity itself declares.
internal sealed class RoutingSlipDynamicConsumer(
    IServiceProvider services,
    IDynamicActivityRegistry dynamicActivityRegistry,
    ActivityRunner runner,
    ILogger<RoutingSlipDynamicConsumer> logger) : IConsumer<RoutingSlipMessageWrapped<DynamicRoutingMessage>>
{
    public async Task ConsumeAsync(IConsumeContext<RoutingSlipMessageWrapped<DynamicRoutingMessage>> context,
        CancellationToken token = default)
    {
        var consumerType = context.GetPayload<ConsumerContextWrapped>().ConsumerType;
        var slip = SlipData.Of(context);
        var message = context.Message.Message;

        // The activity reads the exchange of its own destination, so a step for another destination only gets here
        // through a binding left over from earlier versions and is dropped.
        var myDestination = dynamicActivityRegistry.GetDestination(consumerType);
        if (myDestination is null || myDestination != message.Destination)
        {
            logger.LogWarning(
                "[RoutingSlipConsumer] Dropping a step for {Destination} that reached {Activity}, which is " +
                "registered for {Registered}.", message.Destination, consumerType.Name, myDestination);
            return;
        }

        if (ActivityShape.First(consumerType) is not { } shape)
            throw new RoutingSlipException.ActivityNotResolved(consumerType, null, slip.TrackingNumber);

        var argument = JsonSerializer.Deserialize(message.Json, shape.ArgumentType,
            MessagingConstants.JsonSerializerOptions);
        await runner.DispatchExecuteAsync(services.GetService(shape.ProxyType), argument, shape.ArgumentType,
            consumerType, slip, token);
    }
}
