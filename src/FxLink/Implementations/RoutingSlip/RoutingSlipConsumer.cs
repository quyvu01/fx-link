using System.Collections.Concurrent;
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

internal class RoutingSlipConsumer<TVariable, TMessage>(
    IServiceProvider services,
    IDynamicActivityRegistry dynamicActivityRegistry,
    ILogger<RoutingSlipConsumer<TVariable, TMessage>> logger)
    : IConsumer<RoutingSlipMessageWrapped<TMessage>> where TVariable : RoutingSlipMessageWrapped<TMessage>
    where TMessage : class
{
    private static readonly ConcurrentDictionary<(Type ArgumentType, Type ConsumerType), Type> ActivityLookup = [];

    private static readonly ConcurrentDictionary<Type, (Type ArgumentType, Type LogType)?> CompensateShapeLookup = [];


    public async Task ConsumeAsync(IConsumeContext<RoutingSlipMessageWrapped<TMessage>> context,
        CancellationToken token = default)
    {
        var consumerContextWrapped = context.GetPayload<ConsumerContextWrapped>();
        var consumerType = consumerContextWrapped.ConsumerType;
        var remainingItineraries = context.Message.RemainingItineraries;
        var activityLog = context.Message.ActivityLogs;
        var variables = context.Message.Variables;
        var trackingNumber = context.Headers.Get<Guid>(RoutingSlipHeaders.TrackingNumberKey);
        var subscription = context.Headers.Get<RoutingSlipSubscription>(RoutingSlipHeaders.SubscriptionKey);
        var routingSlipContext = new ConsumeContext<TMessage>(context.Message.Message, context, context.RequesterId);
        var slip = new SlipData([.. remainingItineraries], activityLog, variables,
            routingSlipContext, trackingNumber, subscription);

        if (context.Message.Message is ActivityLogEntry logEntry)
        {
            await CompensateAsync(new CompensationData(logEntry, consumerType, slip), token);
            return;
        }
        
        if (context.Message.Message is DynamicRoutingMessage dynamicMessage)
        {
            await ConsumeDynamicAsync(dynamicMessage, consumerType, slip, token);
            return;
        }
        
        var argumentType = typeof(TMessage);
        
        var activityProxyType = ActivityLookup.GetOrAdd((argumentType, consumerType),
            static types =>
            {
                var executeActivityInterface = types.ConsumerType
                    .GetInterfaces()
                    .Where(a => a.IsGenericType)
                    .Where(a =>
                    {
                        var genericTypeDefinition = a.GetGenericTypeDefinition();
                        return genericTypeDefinition == typeof(IExecuteActivity<>) ||
                               genericTypeDefinition == typeof(IExecuteActivity<,>);
                    })
                    .FirstOrDefault(a => a.GetGenericArguments().First() == types.ArgumentType);
                if (executeActivityInterface is null) return null;
        
                var genericArguments = executeActivityInterface.GetGenericArguments();
                var proxyOpenType = genericArguments.Length == 1
                    ? typeof(IExecuteActivityProxy<>)
                    : typeof(IExecuteActivityProxy<,>);
                return proxyOpenType.MakeGenericType(genericArguments);
            });
        if (activityProxyType is null)
            throw new RoutingSlipException.ActivityNotResolved(consumerType, argumentType, slip.TrackingNumber);
        var activityProxy = services.GetService(activityProxyType);
        await DispatchExecuteAsync(activityProxy, context.Message.Message, argumentType, consumerType, slip, token);
    }


    // Same shape as CompensateShapeLookup, generalized to also cover the no-logs case (LogType can
    // itself be null even when a match is found). Only the DynamicRoutingMessage branch needs
    // this: there, argumentType isn't known upfront the way it is for a normal typed delivery
    // (there, the wire's own exchange already implies TVariable) — it has to be discovered from
    // consumerType's own IExecuteActivity<>/IExecuteActivity<,> shape, same as compensate does.
    private static readonly ConcurrentDictionary<Type, (Type ArgumentType, Type LogType)?> DynamicShapeLookup = [];

    // Entry point for a Uri-addressed step. consumerType is already correctly resolved (each
    // dynamically-addressed activity gets its own queue on DynamicRoutingMessage's shared exchange,
    // per RoutingSlipConfigurator), so this only needs to (a) confirm the message is actually meant
    // for THIS activityType — several activities share the fanout, same as ActivityLogEntry — and
    // (b) recover the real argument type/shape that AddActivity<TActivity>(uri) discovered via
    // reflection at startup, since the sender never had (or wanted) a compile-time reference to it.
    private async Task ConsumeDynamicAsync(DynamicRoutingMessage message, Type consumerType, SlipData slip,
        CancellationToken token)
    {
        var myDestination = dynamicActivityRegistry.GetDestination(consumerType);
        if (myDestination is null || myDestination != message.Destination)
        {
            // Each activity now reads its own destination's exchange only, so this is a message that came in through
            // a binding left over from the shared exchange of earlier versions. It belongs to another activity.
            logger.LogWarning(
                "[RoutingSlipConsumer] Dropping a step for {Destination} that reached {Activity}, which is " +
                "registered for {Registered}.", message.Destination, consumerType.Name, myDestination);
            return;
        }
    
        var shape = DynamicShapeLookup.GetOrAdd(consumerType, static type =>
        {
            var executeActivityInterface = type.GetInterfaces()
                .Where(a => a.IsGenericType)
                .FirstOrDefault(a => a.GetGenericTypeDefinition() == typeof(IExecuteActivity<>) ||
                                     a.GetGenericTypeDefinition() == typeof(IExecuteActivity<,>));
            if (executeActivityInterface is null) return null;
            var genericArguments = executeActivityInterface.GetGenericArguments();
            return (genericArguments[0], genericArguments.Length == 2 ? genericArguments[1] : null);
        });
        if (shape is not { } resolvedShape)
            throw new RoutingSlipException.ActivityNotResolved(consumerType, null, slip.TrackingNumber);
    
        var (argumentType, logType) = resolvedShape;
        var argument = JsonSerializer.Deserialize(message.Json, argumentType,
            MessagingConstants.JsonSerializerOptions);
    
        var activityProxyType = logType is null
            ? typeof(IExecuteActivityProxy<>).MakeGenericType(argumentType)
            : typeof(IExecuteActivityProxy<,>).MakeGenericType(argumentType, logType);
        var activityProxy = services.GetService(activityProxyType);
    
        await DispatchExecuteAsync(activityProxy, argument, argumentType, consumerType, slip, token);
    }

    // Shared by the normal typed path and the dynamic (Uri) path once each has resolved: the real
    // argument object, its real type, and the matching activity proxy instance. Everything past
    // that point — call Execute, branch on Completed/Fault, advance or compensate — is identical
    // regardless of how the caller found its way here.
    private async Task DispatchExecuteAsync(object activityProxy, object argument, Type argumentType,
        Type consumerType, SlipData slip, CancellationToken token)
    {
        switch (activityProxy)
        {
            case ExecuteActivityArgProxy executeActivityArgProxy:
            {
                var result = await executeActivityArgProxy.ExecuteAsync(argument, slip.Context, token);
                if (result.ExecuteResultState is ExecuteResultState.Completed)
                {
                    await PublishEventAsync(slip, RoutingSlipEventKind.ActivityCompleted, consumerType, argument,
                        token: token);
                    await PublishNextAsync(slip, token);
                    return;
                }
    
                if (result.ExecuteResultState is ExecuteResultState.Terminated)
                {
                    await TerminateAsync(slip, consumerType, argument, token);
                    return;
                }
    
                if (result.ExecuteResultState is ExecuteResultState.Revised)
                {
                    await RevisedAsync(slip, RevisedOf(result, slip), consumerType, argument, token: token);
                    return;
                }
    
                await PublishEventAsync(slip, RoutingSlipEventKind.ActivityFaulted, consumerType, argument,
                    exception: result.Exception, token: token);
                logger.LogWarning(result.Exception,
                    "[RoutingSlipConsumer] Execute faulted for {ArgumentType} on routing slip " +
                    "{CorrelationId}; starting compensate.", argumentType.Name, slip.Context.CorrelationId);
                await PublishCompensateAsync(slip, token);
                return;
            }
            case ExecuteActivityArgLogProxy executeActivityArgLogProxy:
            {
                var result = await executeActivityArgLogProxy.ExecuteAsync(argument, slip.Context, token);
                if (result.ExecuteResultState is ExecuteResultState.Completed)
                {
                    var completedEntry = new ActivityLogEntry(
                        argumentType.AssemblyQualifiedName,
                        result.Logs?.GetType().AssemblyQualifiedName,
                        JsonSerializer.Serialize(result.Logs, result.Logs?.GetType() ?? typeof(object),
                            MessagingConstants.JsonSerializerOptions));
                    ActivityLogEntry[] activityLogs = [.. slip.ActivityLogs ?? [], completedEntry];
    
                    await PublishEventAsync(slip, RoutingSlipEventKind.ActivityCompleted, consumerType, argument,
                        completedEntry.LogJson, token: token);
                    await PublishNextAsync(slip with { ActivityLogs = activityLogs }, token);
                    return;
                }
    
                if (result.ExecuteResultState is ExecuteResultState.Terminated)
                {
                    await TerminateAsync(slip, consumerType, argument, token);
                    return;
                }
    
                if (result.ExecuteResultState is ExecuteResultState.Revised)
                {
                    var completedEntry = new ActivityLogEntry(
                        argumentType.AssemblyQualifiedName,
                        result.Logs?.GetType().AssemblyQualifiedName,
                        JsonSerializer.Serialize(result.Logs, result.Logs?.GetType() ?? typeof(object),
                            MessagingConstants.JsonSerializerOptions));
                    ActivityLogEntry[] activityLogs = [.. slip.ActivityLogs ?? [], completedEntry];
    
                    await RevisedAsync(slip with { ActivityLogs = activityLogs }, result.RevisedItinerary, consumerType,
                        argument, completedEntry.LogJson, token);
                    return;
                }
    
                await PublishEventAsync(slip, RoutingSlipEventKind.ActivityFaulted, consumerType, argument,
                    exception: result.Exception, token: token);
                logger.LogWarning(result.Exception,
                    "[RoutingSlipConsumer] Execute faulted for {ArgumentType} on routing slip " +
                    "{CorrelationId}; starting compensate.", argumentType.Name, slip.Context.CorrelationId);
                await PublishCompensateAsync(slip, token);
                return;
            }
            default:
                throw new RoutingSlipException.ActivityNotResolved(consumerType, argumentType, slip.TrackingNumber);
        }
    }

    // The activity asked to end the slip: it counts as completed, its steps after it are skipped, and
    // the slip then completes like any other. Nothing is compensated, there is no fault. Completed is therefore still the
    // last event of every slip that did not fault, and Terminated says that it ended early and what it skipped.
    private async Task TerminateAsync(SlipData slip, Type consumerType, object argument, CancellationToken token)
    {
        var skipped = StepNames(slip.RemainingItineraries ?? []);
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
        object argument,
        string logJson = null, CancellationToken token = default)
    {
        var previous = slip.RemainingItineraries ?? [];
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
    
        var variables = slip.Variables;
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
    
    private async Task PublishNextAsync(SlipData slip, CancellationToken token = default)
    {
        var context = slip.Context;
        var remainingItineraries = slip.RemainingItineraries;
        if (remainingItineraries is not { Count: > 0 })
        {
            logger.LogInformation("[RoutingSlipConsumer] Routing slip {CorrelationId} completed.",
                context.CorrelationId);
            await PublishEventAsync(slip, RoutingSlipEventKind.Completed, token: token);
            return;
        }
    
        var nextItineraryStep = remainingItineraries.First();
        ItineraryStep[] remainingArgs = [.. remainingItineraries.Skip(1)];
        var nextArgType = Type.GetType(nextItineraryStep.AssemblyQualifiedName)
                          ?? throw new RoutingSlipException.UnknownArgumentType(
                              nextItineraryStep.AssemblyQualifiedName);
    
        var nextArg = JsonSerializer.Deserialize(nextItineraryStep.Json, nextArgType,
            MessagingConstants.JsonSerializerOptions);

        // The state of the slip travels in the body: the next step is the message, wrapped with what is left.
        await PublishWrappedAsync(nextArgType, nextArg, slip, remainingArgs, slip.ActivityLogs, token);
    }

    // Publishes message as a RoutingSlipMessageWrapped<messageType> that carries the slip's state. The context the
    // headers (tracking number, subscription, correlation) travel in is the one of the delivery being handled.
    private async Task PublishWrappedAsync(Type messageType, object message, SlipData slip,
        IReadOnlyCollection<ItineraryStep> remainingItineraries, IReadOnlyCollection<ActivityLogEntry> activityLogs,
        CancellationToken token)
    {
        var wrappedType = typeof(RoutingSlipMessageWrapped<>).MakeGenericType(messageType);
        var wrapped = (RoutingSlipMessageWrapped)Activator.CreateInstance(wrappedType)!;
        wrappedType.GetProperty(nameof(RoutingSlipMessageWrapped<>.Message))!.SetValue(wrapped, message);
        wrapped.RemainingItineraries = remainingItineraries;
        wrapped.ActivityLogs = activityLogs;
        wrapped.Variables = slip.Variables;

        var publisher = services.GetRequiredService(typeof(IRoutingSlipPublisher<>).MakeGenericType(wrappedType));
        var routingSlipPublisher = (RoutingSlipPublisher)publisher;
        ((IInternalContext)routingSlipPublisher).SetContext(new RoutingSlipContext(slip.Context));
        await routingSlipPublisher.PublishAsync(wrapped, _ => { }, token);
    }

    private async Task CompensateAsync(CompensationData compensationData, CancellationToken token)
    {
        var consumerType = compensationData.ConsumerType;
        var compensateShape = CompensateShapeLookup.GetOrAdd(consumerType, static type =>
        {
            var executeActivityInterface = type.GetInterfaces()
                .FirstOrDefault(a => a.IsGenericType && a.GetGenericTypeDefinition() == typeof(IExecuteActivity<,>));
            if (executeActivityInterface is null) return null;
            var genericArguments = executeActivityInterface.GetGenericArguments();
            return (genericArguments[0], genericArguments[1]);
        });
        var logEntry = compensationData.LogEntry;
        var slip = compensationData.Slip;
        // Only an activity with a log is registered for ActivityLogEntry, so a consumer without that shape never gets here.
        if (compensateShape is not { } shape)
            throw new RoutingSlipException.CompensationNotResolved(consumerType, logEntry.LogAssemblyQualifiedName,
                slip.TrackingNumber);
    
        var (argumentType, logType) = shape;
        // Every compensatable activity listens on the one ActivityLogEntry exchange and takes only its own entries.
        if (argumentType.AssemblyQualifiedName != logEntry.ArgumentAssemblyQualifiedName ||
            logType.AssemblyQualifiedName != logEntry.LogAssemblyQualifiedName)
            return;
    
        var proxyType = typeof(IExecuteActivityProxy<,>).MakeGenericType(argumentType, logType);
        if (services.GetService(proxyType) is not ExecuteActivityArgLogProxy proxy)
            throw new RoutingSlipException.CompensationNotResolved(consumerType, logType.FullName,
                slip.TrackingNumber);
    
        var log = JsonSerializer.Deserialize(logEntry.LogJson, logType, MessagingConstants.JsonSerializerOptions);
        var context = slip.Context;
        var compensateResult = await proxy.CompensateAsync(log, context, token);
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
    
    private async Task PublishCompensateAsync(SlipData slip, CancellationToken token = default)
    {
        var context = slip.Context;
        var activityLogEntries = slip.ActivityLogs;
        if (activityLogEntries is not { Count: > 0 })
        {
            logger.LogInformation("[RoutingSlipConsumer] Routing slip {CorrelationId} compensated.",
                context.CorrelationId);
            await PublishEventAsync(slip, RoutingSlipEventKind.Faulted, token: token);
            return;
        }
    
        var entryToCompensate = activityLogEntries.Last();
        ActivityLogEntry[] remainingActivityLog = [.. activityLogEntries.Take(activityLogEntries.Count - 1)];
    
        await PublishWrappedAsync(typeof(ActivityLogEntry), entryToCompensate, slip, [], remainingActivityLog, token);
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