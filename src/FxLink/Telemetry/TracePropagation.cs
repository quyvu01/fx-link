using System.Diagnostics;
using FxLink.Configurators;
using FxLink.Contexts;

namespace FxLink.Telemetry;

// W3C trace context in the headers of a message. The headers of a message are in its body and, copied by
// ITransportHeaderBuilder, on the broker message, so every transport and the outbox (which stores the headers) carry the
// context without knowing about it. The propagator is DistributedContextPropagator.Current, which OpenTelemetry may
// have replaced, so baggage and the formats of the application are honoured.
internal static class TracePropagation
{
    private static readonly DistributedContextPropagator.PropagatorSetterCallback Setter =
        (carrier, name, value) => ((IHeaders)carrier).Set(name, value);

    private static readonly DistributedContextPropagator.PropagatorGetterCallback Getter = Get;

    private static void Get(object carrier, string name, out string value, out IEnumerable<string> values)
    {
        values = null;
        value = ((IHeaders)carrier).Get<string>(name);
    }

    // Writes the context of the activity, or of the current one when FxLink has no activity of its own (nothing listens to
    // its source) so that a trace of the application still goes on through the message. When there is neither, the
    // headers are left as they are: a message passed on from one that was consumed keeps the context it came with.
    internal static void Inject(Activity activity, IHeaders headers)
    {
        activity ??= Activity.Current;
        if (activity is null) return;
        DistributedContextPropagator.Current.Inject(activity, headers, Setter);
    }

    internal static bool TryExtract(IHeaders headers, out ActivityContext context,
        out IEnumerable<KeyValuePair<string, string>> baggage)
    {
        context = default;
        baggage = null;
        if (headers is null) return false;
        var propagator = DistributedContextPropagator.Current;
        propagator.ExtractTraceIdAndState(headers, Getter, out var traceParent, out var traceState);
        baggage = propagator.ExtractBaggage(headers, Getter);
        return traceParent is not null && ActivityContext.TryParse(traceParent, traceState, true, out context);
    }

    // Starts an activity that goes on from the context a message carries; a message that carries none starts a trace.
    internal static Activity StartFrom(IHeaders headers, string name, ActivityKind kind)
    {
        if (!FxLinkTelemetry.Source.HasListeners()) return null;
        TryExtract(headers, out var parent, out var baggage);
        var activity = FxLinkTelemetry.Source.StartActivity(name, kind, parent);
        if (activity is null || baggage is null) return activity;
        foreach (var (key, value) in baggage) activity.AddBaggage(key, value);
        return activity;
    }

    internal static string HeaderOf(IHeaders headers, string key) => headers?.Get<string>(key);

    internal static bool Carries(IHeaders headers) =>
        headers is not null && headers.TryGetHeader(MessagingConstants.Headers.TraceParentKey, out _);
}
