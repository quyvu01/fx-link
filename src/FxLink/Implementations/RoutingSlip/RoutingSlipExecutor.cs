using System.Diagnostics.CodeAnalysis;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Contexts;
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
        routingSlipBuilder.Build();

        var headers = routingSlipBuilder.Headers;
        var nextItineraryStep = routingSlipBuilder.NextStep;
        var routingSlipContext = new RoutingSlipContext(context);

        var publisher = serviceProvider
            .GetRequiredService(typeof(IRoutingSlipPublisher<>).MakeGenericType(nextItineraryStep.GetType()));
        var routingSlipPublisher = (RoutingSlipPublisher)publisher;
        ((IInternalContext)routingSlipPublisher).SetContext(routingSlipContext);
        
        nextItineraryStep.RemainingItineraries = routingSlipBuilder.RemainItinerarySteps;
        nextItineraryStep.ActivityLogs = [];
        nextItineraryStep.Variables = headers;

        await routingSlipPublisher.PublishAsync(nextItineraryStep, ctx =>
        {
            if (ctx is not RoutingSlipContext rsCtx) return;
            rsCtx.TrackingNumber = routingSlipBuilder.TrackingNumber;
            rsCtx.Subscription = routingSlipBuilder.Subscription;
        }, token);
    }
}