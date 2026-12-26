namespace FxLink.Exceptions;

/// <summary>
/// Groups the exceptions thrown by FxLink.RoutingSlip (activity execution/compensation reported as
/// faulted without an explicit exception).
/// </summary>
public static class RoutingSlipException
{
    /// <summary>A routing slip was run without a tracking number (or with an empty one).</summary>
    public sealed class MissingTrackingNumber()
        : DistributedException("A routing slip needs a tracking number: call AddTrackingNumber with a non-empty Guid.");

    /// <summary>A routing slip was run with nothing to execute.</summary>
    public sealed class EmptyItinerary()
        : DistributedException("A routing slip needs at least one argument: call AddActivity before running it.");

    /// <summary>The type of an itinerary step cannot be loaded in this process.</summary>
    public sealed class UnknownArgumentType(string assemblyQualifiedName)
        : DistributedException(
            $"The routing slip argument type '{assemblyQualifiedName}' cannot be loaded in this process.");

    /// <summary>
    /// A routing slip step reached this process but no activity can run it. Thrown so the delivery goes through retry
    /// and dead-letter and the slip is stopped with its message kept, instead of being acknowledged and lost.
    /// </summary>
    public sealed class ActivityNotResolved(Type activityType, Type argumentType, Guid trackingNumber)
        : DistributedException(
            $"Routing slip {trackingNumber}: activity {activityType.FullName} cannot run an argument of " +
            $"{argumentType?.FullName ?? "an unknown type"}: it has no matching execute activity registered.");

    /// <summary>A compensate step reached this process but no activity can compensate it.</summary>
    public sealed class CompensationNotResolved(Type activityType, string logType, Guid trackingNumber)
        : DistributedException(
            $"Routing slip {trackingNumber}: activity {activityType.FullName} cannot compensate a log of {logType}: " +
            "it has no matching compensate activity registered.");

    /// <summary>Two activities were registered under the same Uri (after normalizing it).</summary>
    public sealed class DuplicateDestination(string destination, Type first, Type second)
        : DistributedException(
            $"Destination '{destination}' is registered for both {first.FullName} and {second.FullName}. " +
            "Every Uri-addressed activity needs its own Uri.");

    /// <summary>An activity called IExecuteContext.Fault() without providing an exception.</summary>
    public sealed class ExecuteFaultedWithoutException(Type argumentType)
        : DistributedException(
            $"Execute for argument {argumentType.FullName} faulted without providing an exception. " +
            "Use Fault(exception) to include failure details.");

    /// <summary>An activity called ICompensateContext.Fault() without providing an exception.</summary>
    public sealed class CompensateFaultedWithoutException(Type logType)
        : DistributedException(
            $"Compensate for log {logType.FullName} faulted without providing an exception. " +
            "Use Fault(exception) to include failure details.");
}
