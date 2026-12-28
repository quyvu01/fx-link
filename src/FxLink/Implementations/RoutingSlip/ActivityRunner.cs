using System.Diagnostics;
using System.Text.Json;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Exceptions;
using FxLink.Telemetry;
using Microsoft.Extensions.Logging;

namespace FxLink.Implementations.RoutingSlip;

// Runs the activity of a delivery and moves its slip on, for a typed step and an addressed one alike.
internal sealed class ActivityRunner(
    RoutingSlipEventPublisher events,
    RoutingSlipSender sender,
    ILogger<ActivityRunner> logger)
{
    // Runs the activity and moves the slip on, the same for a typed step and an addressed one: complete (with a log, if
    // the activity has one), terminate, revise or fault.
    internal async Task DispatchExecuteAsync(object activityProxy, object argument, Type argumentType,
        Type consumerType, SlipData slip, CancellationToken token)
    {
        // The span lasts through the activity and the moving of the slip on, so the events it publishes and the next
        // step it sends are its children: a slip is one trace, a step after the other.
        using var span = FxLinkTelemetry.Source.StartActivity($"{consumerType.DisplayName()} execute",
            ActivityKind.Internal);
        span?.SetTag(FxLinkTelemetry.Tags.RoutingSlipTrackingNumber, slip.TrackingNumber.ToString("D"));
        span?.SetTag(FxLinkTelemetry.Tags.RoutingSlipActivity, consumerType.FullName);
        try
        {
            await ExecuteAsync(activityProxy, argument, argumentType, consumerType, slip, span, token);
        }
        catch (Exception ex)
        {
            span.RecordException(ex);
            throw;
        }
    }

    private async Task ExecuteAsync(object activityProxy, object argument, Type argumentType, Type consumerType,
        SlipData slip, Activity span, CancellationToken token)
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

        span?.SetTag(FxLinkTelemetry.Tags.RoutingSlipResult, state.ToString().ToLowerInvariant());
        if (state is not (ExecuteResultState.Completed or ExecuteResultState.Terminated or ExecuteResultState.Revised)
            && exception is not null)
            span.RecordException(exception);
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
}
