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

// An entry of the activity log, delivered to compensate the activity that wrote it.
internal sealed class RoutingSlipCompensateConsumer(
    IServiceProvider services,
    RoutingSlipEventPublisher events,
    RoutingSlipSender sender,
    ILogger<RoutingSlipCompensateConsumer> logger) : IConsumer<RoutingSlipMessageWrapped<ActivityLogEntry>>
{
    public async Task ConsumeAsync(IConsumeContext<RoutingSlipMessageWrapped<ActivityLogEntry>> context,
        CancellationToken token = default)
    {
        var consumerType = context.GetPayload<ConsumerContextWrapped>().ConsumerType;
        var logEntry = context.Message.Message;
        var slip = SlipData.Of(context);
        // Only an activity with a log is registered for ActivityLogEntry, so a consumer without one never gets here.
        if (ActivityShape.WithLog(consumerType) is not { } shape)
            throw new RoutingSlipException.CompensationNotResolved(consumerType, logEntry.LogAssemblyQualifiedName,
                slip.TrackingNumber);

        var (argumentType, logType) = shape;
        // Every compensatable activity listens on the one ActivityLogEntry exchange and takes only its own entries.
        if (argumentType.AssemblyQualifiedName != logEntry.ArgumentAssemblyQualifiedName ||
            logType.AssemblyQualifiedName != logEntry.LogAssemblyQualifiedName)
            return;

        if (services.GetService(shape.ProxyType) is not ExecuteActivityArgLogProxy proxy)
            throw new RoutingSlipException.CompensationNotResolved(consumerType, logType.FullName,
                slip.TrackingNumber);

        var log = JsonSerializer.Deserialize(logEntry.LogJson, logType, MessagingConstants.JsonSerializerOptions);
        var compensateResult = await proxy.CompensateAsync(log, slip.Context, token);
        if (!compensateResult.IsCompensated)
        {
            // A compensation that fails ends the rollback: the entries before it are not
            // compensated, because undoing them on top of a step that could not be undone is not safe to guess at.
            logger.LogError(compensateResult.Exception,
                "[RoutingSlipConsumer] Compensate faulted for {LogType} on routing slip {TrackingNumber}; " +
                "the rollback is stopped.", logType.Name, slip.TrackingNumber);
            await events.PublishAsync(slip, RoutingSlipEventKind.ActivityCompensationFailed,
                new(consumerType, LogJson: logEntry.LogJson, Exception: compensateResult.Exception), token);
            await events.PublishAsync(slip, RoutingSlipEventKind.CompensationFailed,
                new(Exception: compensateResult.Exception), token);
            return;
        }

        await events.PublishAsync(slip, RoutingSlipEventKind.ActivityCompensated,
            new(consumerType, LogJson: logEntry.LogJson), token);
        await sender.SendCompensateAsync(slip, token);
    }
}
