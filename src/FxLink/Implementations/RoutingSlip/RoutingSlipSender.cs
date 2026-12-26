using FxLink.Abstractions.RoutingSlip;
using FxLink.Contexts;
using FxLink.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FxLink.Implementations.RoutingSlip;

// Moves a slip on: publishes its next step, or the next entry of its log to compensate, wrapped with the state of the
// slip. The headers they travel with (tracking number, subscription, correlation) are the ones of the delivery being
// handled.
internal sealed class RoutingSlipSender(
    IServiceProvider services,
    RoutingSlipEventPublisher events,
    ILogger<RoutingSlipSender> logger)
{
    // The first of the steps left is the message, wrapped with the steps after it, the log and the variables. With
    // none left, the slip is complete.
    internal async Task SendNextAsync(SlipData slip, CancellationToken token = default)
    {
        if (slip.RemainingItineraries is not { Count: > 0 } remaining)
        {
            logger.LogInformation("[RoutingSlipConsumer] Routing slip {CorrelationId} completed.",
                slip.Context.CorrelationId);
            await events.PublishAsync(slip, RoutingSlipEventKind.Completed, token: token);
            return;
        }

        var next = remaining.First();
        var factory = (RoutingSlipMessageFactory)services
            .GetRequiredService(typeof(IRoutingSlipMessageFactory<>).MakeGenericType(next.ItineraryStepType));
        var wrapped = factory.CreateWrapped(next);
        wrapped.RemainingItineraries = [.. remaining.Skip(1)];
        wrapped.ActivityLogs = slip.ActivityLogs;
        wrapped.Variables = slip.Variables;
        await SendAsync(wrapped, slip, token);
    }

    // The last entry of the log is the message, wrapped with the entries before it. With none left, the slip is over.
    internal async Task SendCompensateAsync(SlipData slip, CancellationToken token = default)
    {
        if (slip.ActivityLogs is not { Count: > 0 } activityLogs)
        {
            logger.LogInformation("[RoutingSlipConsumer] Routing slip {CorrelationId} compensated.",
                slip.Context.CorrelationId);
            await events.PublishAsync(slip, RoutingSlipEventKind.Faulted, token: token);
            return;
        }

        await SendAsync(new RoutingSlipMessageWrapped<ActivityLogEntry>
        {
            Message = activityLogs.Last(),
            RemainingItineraries = [],
            ActivityLogs = [.. activityLogs.Take(activityLogs.Count - 1)],
            Variables = slip.Variables
        }, slip, token);
    }

    private async Task SendAsync(RoutingSlipMessageWrapped wrapped, SlipData slip, CancellationToken token)
    {
        var publisher = (RoutingSlipPublisher)services
            .GetRequiredService(typeof(IRoutingSlipPublisher<>).MakeGenericType(wrapped.GetType()));
        ((IInternalContext)publisher).SetContext(new RoutingSlipContext(slip.Context));
        await publisher.PublishAsync(wrapped, _ => { }, token);
    }
}
