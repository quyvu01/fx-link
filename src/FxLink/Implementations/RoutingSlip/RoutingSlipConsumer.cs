using System.Collections.Concurrent;
using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Exceptions;
using FxLink.Extensions;
using FxLink.Registries;
using FxLink.Wrappers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FxLink.Implementations.RoutingSlip;

internal class RoutingSlipConsumer<TVariable>(
    IServiceProvider services,
    IDynamicActivityRegistry dynamicActivityRegistry,
    ILogger<RoutingSlipConsumer<TVariable>> logger)
    : IConsumer<TVariable> where TVariable : class
{
    private static readonly ConcurrentDictionary<(Type ArgumentType, Type ConsumerType), Type> ActivityLookup = [];

    private static readonly ConcurrentDictionary<Type, (Type ArgumentType, Type LogType)?> CompensateShapeLookup = [];

    // Same shape as CompensateShapeLookup, generalized to also cover the no-logs case (LogType can
    // itself be null even when a match is found). Only the DynamicRoutingMessage branch needs
    // this: there, argumentType isn't known upfront the way it is for a normal typed delivery
    // (there, the wire's own exchange already implies TVariable) — it has to be discovered from
    // consumerType's own IExecuteActivity<>/IExecuteActivity<,> shape, same as compensate does.
    private static readonly ConcurrentDictionary<Type, (Type ArgumentType, Type LogType)?> DynamicShapeLookup = [];

    public async Task ConsumeAsync(IConsumeContext<TVariable> context, CancellationToken token = default)
    {
        var consumerContextWrapped = context.GetPayload<ConsumerContextWrapped>();
        var consumerType = consumerContextWrapped.ConsumerType;
        if (!typeof(IExecuteActivity).IsAssignableFrom(consumerType)) return;
        var remainingItineraries = context.Headers
            .Get<IReadOnlyList<ItineraryStep>>(RoutingSlipHeaders.RemainingItineraryKey);
        var activityLog = context.Headers.Get<IReadOnlyList<ActivityLogEntry>>(RoutingSlipHeaders.ActivityLogKey);
        var trackingNumber = context.Headers.Get<Guid>(RoutingSlipHeaders.TrackingNumberKey);
        var subscription = context.Headers.Get<RoutingSlipSubscription>(RoutingSlipHeaders.SubscriptionKey);
        var slip = new SlipData(remainingItineraries, activityLog, context.Headers.GetVariables(),
            context, trackingNumber, subscription);

        if (context.Message is ActivityLogEntry logEntry)
        {
            await CompensateAsync(new CompensationData(logEntry, consumerType, slip), token);
            return;
        }

        if (context.Message is DynamicRoutingMessage dynamicMessage)
        {
            await ConsumeDynamicAsync(dynamicMessage, consumerType, slip, token);
            return;
        }

        var argumentType = typeof(TVariable);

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
        await DispatchExecuteAsync(activityProxy, context.Message, argumentType, consumerType, slip, token);
    }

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
                if (result.IsCompleted)
                {
                    await PublishNextAsync(slip, token);
                    return;
                }

                logger.LogWarning(result.Exception,
                    "[RoutingSlipConsumer] Execute faulted for {ArgumentType} on routing slip " +
                    "{CorrelationId}; starting compensate.", argumentType.Name, slip.Context.CorrelationId);
                await PublishCompensateAsync(slip, token);
                return;
            }
            case ExecuteActivityArgLogProxy executeActivityArgLogProxy:
            {
                var result = await executeActivityArgLogProxy.ExecuteAsync(argument, slip.Context, token);
                if (result.IsCompleted)
                {
                    var completedEntry = new ActivityLogEntry(
                        argumentType.AssemblyQualifiedName,
                        result.Log?.GetType().AssemblyQualifiedName,
                        JsonSerializer.Serialize(result.Log, result.Log?.GetType() ?? typeof(object),
                            MessagingConstants.JsonSerializerOptions));
                    ActivityLogEntry[] updatedActivityLog = [.. slip.ActivityLogs ?? [], completedEntry];

                    await PublishNextAsync(slip with { ActivityLogs = updatedActivityLog }, token);
                    return;
                }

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

    private async Task PublishNextAsync(SlipData slip, CancellationToken token = default)
    {
        var context = slip.Context;
        var remainingItineraries = slip.RemainingItineraries;
        if (remainingItineraries is not { Count: > 0 })
        {
            logger.LogInformation("[RoutingSlipConsumer] Routing slip {CorrelationId} completed.",
                context.CorrelationId);
            return;
        }

        var nextItineraryStep = remainingItineraries[0];
        ItineraryStep[] remainingArgs = [.. remainingItineraries.Skip(1)];
        var nextArgType = Type.GetType(nextItineraryStep.AssemblyQualifiedName)
                          ?? throw new RoutingSlipException.UnknownArgumentType(
                              nextItineraryStep.AssemblyQualifiedName);

        var routingSlipContext = new RoutingSlipContext(context);
        var publisher = services.GetRequiredService(typeof(IRoutingSlipPublisher<>).MakeGenericType(nextArgType));
        var routingSlipPublisher = (RoutingSlipPublisher)publisher;
        ((IInternalContext)routingSlipPublisher).SetContext(routingSlipContext);

        var nextArg = JsonSerializer.Deserialize(nextItineraryStep.Json, nextArgType,
            MessagingConstants.JsonSerializerOptions);

        await routingSlipPublisher.PublishAsync(nextArg, ctx =>
        {
            if (ctx is not RoutingSlipContext rsCtx) return;
            rsCtx.ActivityLogs = slip.ActivityLogs;
            rsCtx.RemainingItineraries = remainingArgs;
            rsCtx.Variables = slip.Variables;
        }, token);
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
            // As in MassTransit, a compensation that fails ends the rollback: the entries before it are not
            // compensated, because undoing them on top of a step that could not be undone is not safe to guess at.
            logger.LogError(compensateResult.Exception,
                "[RoutingSlipConsumer] Compensate faulted for {LogType} on routing slip {TrackingNumber}; " +
                "the rollback is stopped.", logType.Name, slip.TrackingNumber);
            return;
        }

        await PublishCompensateAsync(slip, token);
    }

    private async Task PublishCompensateAsync(SlipData slip, CancellationToken token = default)
    {
        var context = slip.Context;
        var activityLogEntries = slip.ActivityLogs;
        var variables = slip.Variables;
        if (activityLogEntries is not { Count: > 0 })
        {
            logger.LogInformation("[RoutingSlipConsumer] Routing slip {CorrelationId} compensated.",
                context.CorrelationId);
            return;
        }

        var entryToCompensate = activityLogEntries[^1];
        ActivityLogEntry[] remainingActivityLog = [.. activityLogEntries.Take(activityLogEntries.Count - 1)];

        var routingSlipContext = new RoutingSlipContext(context);
        var publisher = services.GetRequiredService<IRoutingSlipPublisher<ActivityLogEntry>>();
        if (publisher is IInternalContext internalContext) internalContext.SetContext(routingSlipContext);

        await publisher.PublishAsync(entryToCompensate, ctx =>
        {
            if (ctx is not RoutingSlipContext rsCtx) return;
            rsCtx.ActivityLogs = remainingActivityLog;
            rsCtx.RemainingItineraries = [];
            rsCtx.Variables = variables;
        }, token);
    }

    // Everything read off the incoming message that every step below needs, built once in ConsumeAsync.
    private sealed record SlipData(
        IReadOnlyList<ItineraryStep> RemainingItineraries,
        IReadOnlyList<ActivityLogEntry> ActivityLogs,
        IHeaders Variables,
        IConsumeContext<TVariable> Context,
        Guid TrackingNumber,
        RoutingSlipSubscription Subscription);

    private sealed record CompensationData(ActivityLogEntry LogEntry, Type ConsumerType, SlipData Slip);
}