using System.Diagnostics;

namespace FxLink.Telemetry;

// The spans of the data providers (FxLink.EntityFramework): what the outbox, the inbox and the state machines ask of the
// database. A span is made only inside a trace that already runs: the pollers of the outbox ask the database all the time
// and would otherwise each start a trace of their own, one per poll, with nothing to say.
internal static class StoreTelemetry
{
    internal static Activity Start(string store, string operation, string dbSystem)
    {
        if (Activity.Current is null) return null;
        var activity = FxLinkTelemetry.Source.StartActivity($"{store} {operation}", ActivityKind.Client);
        if (activity is null) return null;
        activity.SetTag(FxLinkTelemetry.Tags.Store, store);
        activity.SetTag(FxLinkTelemetry.Tags.DbOperationName, operation);
        if (dbSystem is not null) activity.SetTag(FxLinkTelemetry.Tags.DbSystemName, dbSystem);
        return activity;
    }
}
