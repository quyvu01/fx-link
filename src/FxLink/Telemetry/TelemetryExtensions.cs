using System.Diagnostics;

namespace FxLink.Telemetry;

internal static class TelemetryExtensions
{
    // The "exception" event of the OpenTelemetry semantic conventions, and the error status. A message too long for a tag
    // is not cut: a backend does that itself.
    internal static void RecordException(this Activity activity, Exception exception)
    {
        if (activity is null) return;
        activity.AddEvent(new ActivityEvent("exception", DateTimeOffset.UtcNow, new ActivityTagsCollection
        {
            { "exception.type", exception.GetType().FullName },
            { "exception.message", exception.Message },
            { "exception.stacktrace", exception.ToString() }
        }));
        activity.SetStatus(ActivityStatusCode.Error, exception.Message);
        activity.SetTag(FxLinkTelemetry.Tags.ErrorType, exception.GetType().FullName);
    }

    // The name of a type as a span shows it: a generic one as "Result<Order>", not "Result`1".
    internal static string DisplayName(this Type type)
    {
        if (!type.IsGenericType) return type.Name;
        var name = type.Name;
        var tick = name.IndexOf('`');
        if (tick >= 0) name = name[..tick];
        return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(DisplayName))}>";
    }
}
