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

internal class RoutingSlipConsumer<TMessage>(
    IServiceProvider services,
    IDynamicActivityRegistry dynamicActivityRegistry,
    RoutingSlipEventPublisher events,
    RoutingSlipSender sender,
    ILogger<RoutingSlipConsumer<TMessage>> logger)
    : IConsumer<RoutingSlipMessageWrapped<TMessage>> where TMessage : class
{
    public async Task ConsumeAsync(IConsumeContext<RoutingSlipMessageWrapped<TMessage>> context,
        CancellationToken token = default)
    {
        var consumerType = context.GetPayload<ConsumerContextWrapped>().ConsumerType;
        var wrapped = context.Message;
        var slip = SlipData.Of(context);

        switch (wrapped.Message)
        {
            case ActivityLogEntry logEntry:
                await CompensateAsync(new CompensationData(logEntry, consumerType, slip), token);
                return;
            case DynamicRoutingMessage dynamicMessage:
                await ConsumeDynamicAsync(dynamicMessage, consumerType, slip, token);
                return;
        }

        var argumentType = typeof(TMessage);
        if (ActivityShape.For(consumerType, argumentType) is not { } shape)
            throw new RoutingSlipException.ActivityNotResolved(consumerType, argumentType, slip.TrackingNumber);
        await DispatchExecuteAsync(services.GetService(shape.ProxyType), wrapped.Message, argumentType, consumerType,
            slip, token);
    }

    // A Uri-addressed step. Its activity reads the exchange of its own destination, so a step for another
    // destination only gets here through a binding left over from earlier versions and is dropped. The argument type is
    // not known to the sender, so it is the one the activity itself declares.
    private async Task ConsumeDynamicAsync(DynamicRoutingMessage message, Type consumerType, SlipData slip,
        CancellationToken token)
    {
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
        await DispatchExecuteAsync(services.GetService(shape.ProxyType), argument, shape.ArgumentType, consumerType,
            slip, token);
    }

    // Runs the activity and moves the slip on, the same for a typed step and an addressed one: complete (with a log, if
    // the activity has one), terminate, revise or fault.
    private async Task DispatchExecuteAsync(object activityProxy, object argument, Type argumentType,
        Type consumerType, SlipData slip, CancellationToken token)
    {
        ExecuteResultState state;
        Exception exception;
        RevisedItinerary revised = null;
        ActivityLogEntry completedEntry = null;

        switch (activityProxy)
        {
            case ExecuteActivityArgProxy proxy:
            {
                var result = await proxy.ExecuteAsync(argument, slip.Context, token);
                state = result.ExecuteResultState;
                exception = result.Exception;
                if (state is ExecuteResultState.Revised) revised = RevisedOf(result, slip);
                break;
            }
            case ExecuteActivityArgLogProxy proxy:
            {
                var result = await proxy.ExecuteAsync(argument, slip.Context, token);
                state = result.ExecuteResultState;
                exception = result.Exception;
                revised = result.RevisedItinerary;
                // The log is what compensates the activity if a later step faults.
                if (state is ExecuteResultState.Completed or ExecuteResultState.Revised)
                    completedEntry = new ActivityLogEntry(
                        argumentType.AssemblyQualifiedName,
                        result.Logs?.GetType().AssemblyQualifiedName,
                        JsonSerializer.Serialize(result.Logs, result.Logs?.GetType() ?? typeof(object),
                            MessagingConstants.JsonSerializerOptions));
                break;
            }
            default:
                throw new RoutingSlipException.ActivityNotResolved(consumerType, argumentType, slip.TrackingNumber);
        }

        var completed = completedEntry is null
            ? slip
            : slip with { ActivityLogs = [.. slip.ActivityLogs, completedEntry] };
        switch (state)
        {
            case ExecuteResultState.Completed:
                await events.PublishAsync(slip, RoutingSlipEventKind.ActivityCompleted,
                    new(consumerType, argument, completedEntry?.LogJson), token);
                await sender.SendNextAsync(completed, token);
                return;
            case ExecuteResultState.Terminated:
                await TerminateAsync(slip, consumerType, argument, token);
                return;
            case ExecuteResultState.Revised:
                await RevisedAsync(completed, revised, consumerType, argument, completedEntry?.LogJson, token);
                return;
            default:
                await events.PublishAsync(slip, RoutingSlipEventKind.ActivityFaulted,
                    new(consumerType, argument, Exception: exception), token);
                logger.LogWarning(exception,
                    "[RoutingSlipConsumer] Execute faulted for {ArgumentType} on routing slip " +
                    "{CorrelationId}; starting compensate.", argumentType.Name, slip.Context.CorrelationId);
                await sender.SendCompensateAsync(slip, token);
                return;
        }
    }

    // The activity asked to end the slip: it counts as completed, its steps after it are skipped, and
    // the slip then completes like any other. Nothing is compensated, there is no fault. Completed is therefore still the
    // last event of every slip that did not fault, and Terminated says that it ended early and what it skipped.
    private async Task TerminateAsync(SlipData slip, Type consumerType, object argument, CancellationToken token)
    {
        var skipped = StepNames(slip.RemainingItineraries);
        logger.LogInformation(
            "[RoutingSlipConsumer] {Activity} terminated routing slip {TrackingNumber}; skipping {Count} step(s).",
            consumerType.Name, slip.TrackingNumber, skipped.Length);

        await events.PublishAsync(slip, RoutingSlipEventKind.ActivityCompleted, new(consumerType, argument),
            token);
        await events.PublishAsync(slip, RoutingSlipEventKind.Terminated,
            new(consumerType, argument, SkippedSteps: skipped), token);
        await sender.SendNextAsync(slip with { RemainingItineraries = [] }, token);
    }

    // The activity completed and replaced the steps after it. It is a completed activity (its log stays,
    // so it is compensated if a later step faults), and the slip goes on with the new steps. The new itinerary is built
    // before anything is published: a step that cannot be built must not leave an ActivityCompleted behind for an
    // activity the delivery will run again.
    private async Task RevisedAsync(SlipData slip, RevisedItinerary revisedItinerary, Type consumerType,
        object argument, string logJson, CancellationToken token)
    {
        var previous = slip.RemainingItineraries;
        List<ItineraryStep> steps = [];
        foreach (var step in revisedItinerary.ItinerarySteps)
        {
            switch (step)
            {
                case ItineraryStep itineraryStep:
                    steps.Add(itineraryStep);
                    break;
                case RevisedItinerarySteps:
                    steps.AddRange(previous);
                    break;
                default:
                    throw new InvalidOperationException(
                        $"Routing slip {slip.TrackingNumber}: {step.GetType().Name} is not a step an itinerary can have.");
            }
        }

        logger.LogInformation(
            "[RoutingSlipConsumer] {Activity} revised the itinerary of routing slip {TrackingNumber}: {Previous} step(s) " +
            "became {New}.", consumerType.Name, slip.TrackingNumber, previous.Count, steps.Count);

        await events.PublishAsync(slip, RoutingSlipEventKind.ActivityCompleted,
            new(consumerType, argument, logJson), token);

        // A copy: the variables of the delivery are not changed by a revision it has not published yet.
        var variables = new HeaderBag(slip.Variables);
        foreach (var variable in revisedItinerary.Variables) variables.Set(variable.Key, variable.Value);
        var revised = slip with { RemainingItineraries = steps, Variables = variables };
        await events.PublishAsync(revised, RoutingSlipEventKind.Revised,
            new(consumerType, argument, PreviousSteps: StepNames(previous), NewSteps: StepNames(steps)), token);
        await sender.SendNextAsync(revised, token);
    }

    // Only the result of ExecuteContext.ReviseItinerary carries an itinerary; an IExecuteResult of any other make cannot
    // say it was revised.
    private static RevisedItinerary RevisedOf(IExecuteResult result, SlipData slip) =>
        (result as ExecuteResult)?.RevisedItinerary ?? throw new InvalidOperationException(
            $"Routing slip {slip.TrackingNumber}: the result says the itinerary was revised but does not carry one. " +
            "Return the result of IExecuteContext.ReviseItinerary.");

    private static string[] StepNames(IEnumerable<ItineraryStep> steps) =>
        [.. steps.Select(step => Type.GetType(step.AssemblyQualifiedName)?.Name ?? step.AssemblyQualifiedName)];

    private async Task CompensateAsync(CompensationData compensationData, CancellationToken token)
    {
        var consumerType = compensationData.ConsumerType;
        var logEntry = compensationData.LogEntry;
        var slip = compensationData.Slip;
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

    private sealed record CompensationData(ActivityLogEntry LogEntry, Type ConsumerType, SlipData Slip);
}
