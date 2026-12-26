using System.Collections.Concurrent;
using FxLink.Abstractions.RoutingSlip;

namespace FxLink.Implementations.RoutingSlip;

/// <summary>
/// One IExecuteActivity&lt;TArgument&gt; or IExecuteActivity&lt;TArgument, TLog&gt; an activity implements. LogType is
/// null for an activity without a log.
/// </summary>
internal readonly record struct ActivityShape(Type ArgumentType, Type LogType)
{
    private static readonly ConcurrentDictionary<Type, ActivityShape[]> Cache = [];

    /// <summary>The proxy type that runs an activity of this shape.</summary>
    internal Type ProxyType => LogType is null
        ? typeof(IExecuteActivityProxy<>).MakeGenericType(ArgumentType)
        : typeof(IExecuteActivityProxy<,>).MakeGenericType(ArgumentType, LogType);

    /// <summary>Every shape of the activity, in the order its interfaces are declared.</summary>
    internal static ActivityShape[] Of(Type activityType) => Cache.GetOrAdd(activityType, static type =>
    [
        .. type.GetInterfaces()
            .Where(a => a.IsGenericType)
            .Select(a => (Definition: a.GetGenericTypeDefinition(), Arguments: a.GetGenericArguments()))
            .Where(a => a.Definition == typeof(IExecuteActivity<>) || a.Definition == typeof(IExecuteActivity<,>))
            .Select(a => new ActivityShape(a.Arguments[0], a.Arguments.Length == 2 ? a.Arguments[1] : null))
    ]);

    /// <summary>The shape that takes this argument, or null when the activity does not.</summary>
    internal static ActivityShape? For(Type activityType, Type argumentType) =>
        Of(activityType).Cast<ActivityShape?>().FirstOrDefault(s => s!.Value.ArgumentType == argumentType);

    /// <summary>The first shape of the activity, whatever its argument: for a step whose argument is not known upfront.</summary>
    internal static ActivityShape? First(Type activityType) =>
        Of(activityType).Cast<ActivityShape?>().FirstOrDefault();

    /// <summary>The first shape with a log, the one an activity is compensated through, or null.</summary>
    internal static ActivityShape? WithLog(Type activityType) =>
        Of(activityType).Cast<ActivityShape?>().FirstOrDefault(s => s!.Value.LogType is not null);
}
