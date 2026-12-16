using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Statics;
using Microsoft.Extensions.DependencyInjection;

namespace FxLink.Implementations.RoutingSlip;

internal sealed class RoutingSlipExecutor(IServiceProvider serviceProvider) : IRoutingSlipExecutor
{
    public async Task RunAsync([NotNull] Action<IRoutingSlipBuilder> builder, CancellationToken token = default) =>
        await RunAsync(builder, new RoutingSlipContext(new HeaderBag(), Id.New()), token);

    public async Task RunAsync(Action<IRoutingSlipBuilder> builder, IContext context, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var routingSlipBuilder = new RoutingSlipBuilder();
        builder.Invoke(routingSlipBuilder);
        routingSlipBuilder.ValidateItSelf();

        var args = routingSlipBuilder.ItinerarySteps;
        var headers = routingSlipBuilder.Headers;
        if (args is not { Count: > 0 }) return;
        var nextItineraryStep = args.First();
        ItineraryStep[] remainingArgs = [.. args.Skip(1)];

        var routingSlipContext = new RoutingSlipContext(context);
        
        var nextArgType = Type.GetType(nextItineraryStep.AssemblyQualifiedName);
        if (nextArgType is null) return;
        var publisher = serviceProvider
            .GetRequiredService(typeof(IRoutingSlipPublisher<>).MakeGenericType(nextArgType));
        if (publisher is not RoutingSlipPublisher routingSlipPublisher) return;
        if (routingSlipPublisher is not IInternalContext internalContext) return;
        internalContext.SetContext(routingSlipContext);
        var nextArg = JsonSerializer.Deserialize(nextItineraryStep.Json, nextArgType,
            MessagingConstants.JsonSerializerOptions);

        await routingSlipPublisher.PublishAsync(nextArg, ctx =>
        {
            if (ctx is not RoutingSlipContext rsCtx) return;
            rsCtx.ActivityLogs = [];
            rsCtx.RemainingItineraries = remainingArgs;
            rsCtx.Variables = headers;
            rsCtx.TrackingNumber = routingSlipBuilder.TrackingNumber!.Value;
            rsCtx.Subscription = routingSlipBuilder.Subscription;
        }, token);
    }
}