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
    ILogger<RoutingSlipConsumer<TMessage>> logger)
    : IConsumer<RoutingSlipMessageWrapped<TMessage>> where TMessage : class
{
    public async Task ConsumeAsync(IConsumeContext<RoutingSlipMessageWrapped<TMessage>> context,
        CancellationToken token = default)
    {
        var consumerType = context.GetPayload<ConsumerContextWrapped>().ConsumerType;
        var wrapped = context.Message;
        // A message sent by an older version, or by another producer, can leave any of these out.
        var slip = new SlipData(
            [.. wrapped.RemainingItineraries ?? []],
            wrapped.ActivityLogs ?? [],
            wrapped.Variables ?? new HeaderBag(),
            new ConsumeContext<TMessage>(wrapped.Message, context, context.RequesterId),
            context.Headers.Get<Guid>(RoutingSlipHeaders.TrackingNumberKey),
            context.Headers.Get<RoutingSlipSubscription>(RoutingSlipHeaders.SubscriptionKey));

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
                await PublishEventAsync(slip, RoutingSlipEventKind.ActivityCompleted, consumerType, argument,
                    completedEntry?.LogJson, token: token);
                await PublishNextAsync(completed, token);
                return;
            case ExecuteResultState.Terminated:
                await TerminateAsync(slip, consumerType, argument, token);
                return;
            case ExecuteResultState.Revised:
                await RevisedAsync(completed, revised, consumerType, argument, completedEntry?.LogJson, token);
                return;
            default:
                await PublishEventAsync(slip, RoutingSlipEventKind.ActivityFaulted, consumerType, argument,
                    exception: exception, token: token);
                logger.LogWarning(exception,
                    "[RoutingSlipConsumer] Execute faulted for {ArgumentType} on routing slip " +
                    "{CorrelationId}; starting compensate.", argumentType.Name, slip.Context.CorrelationId);
                await PublishCompensateAsync(slip, token);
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

        await PublishEventAsync(slip, RoutingSlipEventKind.ActivityCompleted, consumerType, argument, token: token);
        await PublishEventAsync(slip, RoutingSlipEventKind.Terminated, consumerType, argument, skippedSteps: skipped,
            token: token);
        await PublishNextAsync(slip with { RemainingItineraries = [] }, token);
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

        await PublishEventAsync(slip, RoutingSlipEventKind.ActivityCompleted, consumerType, argument, logJson,
            token: token);

        // A copy: the variables of the delivery are not changed by a revision it has not published yet.
        var variables = new HeaderBag(slip.Variables);
        foreach (var variable in revisedItinerary.Variables) variables.Set(variable.Key, variable.Value);
        var revised = slip with { RemainingItineraries = steps, Variables = variables };
        await PublishEventAsync(revised, RoutingSlipEventKind.Revised, consumerType, argument,
            previousSteps: StepNames(previous), newSteps: StepNames(steps), token: token);
        await PublishNextAsync(revised, token);
    }

    // Only the result of ExecuteContext.ReviseItinerary carries an itinerary; an IExecuteResult of any other make cannot
    // say it was revised.
    private static RevisedItinerary RevisedOf(IExecuteResult result, SlipData slip) =>
        (result as ExecuteResult)?.RevisedItinerary ?? throw new InvalidOperationException(
            $"Routing slip {slip.TrackingNumber}: the result says the itinerary was revised but does not carry one. " +
            "Return the result of IExecuteContext.ReviseItinerary.");

    private static string[] StepNames(IEnumerable<ItineraryStep> steps) =>
        [.. steps.Select(step => Type.GetType(step.AssemblyQualifiedName)?.Name ?? step.AssemblyQualifiedName)];

    // The next step is the message, wrapped with the state of the slip: the steps after it, the log and the variables.
    private async Task PublishNextAsync(SlipData slip, CancellationToken token = default)
    {
        if (slip.RemainingItineraries is not { Count: > 0 } remaining)
        {
            logger.LogInformation("[RoutingSlipConsumer] Routing slip {CorrelationId} completed.",
                slip.Context.CorrelationId);
            await PublishEventAsync(slip, RoutingSlipEventKind.Completed, token: token);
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
            await PublishEventAsync(slip, RoutingSlipEventKind.ActivityCompensationFailed, consumerType,
                logJson: logEntry.LogJson, exception: compensateResult.Exception, token: token);
            await PublishEventAsync(slip, RoutingSlipEventKind.CompensationFailed,
                exception: compensateResult.Exception, token: token);
            return;
        }

        await PublishEventAsync(slip, RoutingSlipEventKind.ActivityCompensated, consumerType,
            logJson: logEntry.LogJson, token: token);
        await PublishCompensateAsync(slip, token);
    }

    // Sends the last entry of the log to be compensated, with the entries before it. With none left, the slip is over.
    private async Task PublishCompensateAsync(SlipData slip, CancellationToken token = default)
    {
        if (slip.ActivityLogs is not { Count: > 0 } activityLogs)
        {
            logger.LogInformation("[RoutingSlipConsumer] Routing slip {CorrelationId} compensated.",
                slip.Context.CorrelationId);
            await PublishEventAsync(slip, RoutingSlipEventKind.Faulted, token: token);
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

    // Publishes a wrapped message. The headers it travels with (tracking number, subscription, correlation) are the
    // ones of the delivery being handled.
    private async Task SendAsync(RoutingSlipMessageWrapped wrapped, SlipData slip, CancellationToken token)
    {
        var publisher = (RoutingSlipPublisher)services
            .GetRequiredService(typeof(IRoutingSlipPublisher<>).MakeGenericType(wrapped.GetType()));
        ((IInternalContext)publisher).SetContext(new RoutingSlipContext(slip.Context));
        await publisher.PublishAsync(wrapped, _ => { }, token);
    }

    // Tells the subscription (if the slip has one and wants this kind) what just happened. Called before the slip
    // moves on: a retry of the delivery can send the same event again, but a slip that moved
    // on can never be missing its event. A failure to publish is logged and never touches the slip itself.
    private async Task PublishEventAsync(SlipData slip, RoutingSlipEventKind kind, Type activityType = null,
        object argument = null, string logJson = null, Exception exception = null,
        IReadOnlyList<string> skippedSteps = null, IReadOnlyList<string> previousSteps = null,
        IReadOnlyList<string> newSteps = null, CancellationToken token = default)
    {
        if (slip.Subscription is not { } subscription || (subscription.Events & kind) == 0) return;
        try
        {
            var routingSlipEvent = new RoutingSlipEvent(slip.TrackingNumber, kind, DateTime.UtcNow,
                activityType?.Name,
                slip.Variables?.ToDictionary(variable => variable.Key, variable => variable.Value),
                argument is null
                    ? null
                    : JsonSerializer.Serialize(argument, argument.GetType(), MessagingConstants.JsonSerializerOptions),
                logJson, exception?.Message, skippedSteps, previousSteps, newSteps);

            // Its own headers, not the slip's: the itinerary and the activity log are not for the subscriber.
            var publisher = services.GetRequiredService<IRoutingSlipPublisher<RoutingSlipEvent>>();
            if (publisher is IInternalContext internalContext)
                internalContext.SetContext(new RoutingSlipContext(new HeaderBag(), slip.Context.CorrelationId));
            await publisher.PublishAsync(routingSlipEvent, token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "[RoutingSlipConsumer] Could not publish the {Kind} event of routing slip {TrackingNumber}.", kind,
                slip.TrackingNumber);
        }
    }

    // Everything read off the incoming message that every step below needs, built once in ConsumeAsync.
    private sealed record SlipData(
        IReadOnlyCollection<ItineraryStep> RemainingItineraries,
        IReadOnlyCollection<ActivityLogEntry> ActivityLogs,
        IHeaders Variables,
        IConsumeContext<TMessage> Context,
        Guid TrackingNumber,
        RoutingSlipSubscription Subscription);

    private sealed record CompensationData(ActivityLogEntry LogEntry, Type ConsumerType, SlipData Slip);
}