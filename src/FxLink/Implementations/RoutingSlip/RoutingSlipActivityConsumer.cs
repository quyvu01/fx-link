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

// A step of a routing slip, delivered as the argument its activity declares.
internal sealed class RoutingSlipActivityConsumer<TMessage>(IServiceProvider services, ActivityRunner runner)
    : IConsumer<RoutingSlipMessageWrapped<TMessage>> where TMessage : class
{
    public async Task ConsumeAsync(IConsumeContext<RoutingSlipMessageWrapped<TMessage>> context,
        CancellationToken token = default)
    {
        var consumerType = context.GetPayload<ConsumerContextWrapped>().ConsumerType;
        var slip = SlipData.Of(context);
        var argumentType = typeof(TMessage);
        if (ActivityShape.For(consumerType, argumentType) is not { } shape)
            throw new RoutingSlipException.ActivityNotResolved(consumerType, argumentType, slip.TrackingNumber);
        await runner.DispatchExecuteAsync(services.GetService(shape.ProxyType), context.Message.Message, argumentType,
            consumerType, slip, token);
    }
}
