using System.Diagnostics;

namespace FxLink.Telemetry;

// What a transport tells about a send in progress. The activity of the publish is created before the transport is
// reached, so it cannot know the broker or the destination; the transport reports them here, and the behavior that
// started the send reads them back for the span and the metrics. The scope flows with the call, so concurrent sends
// do not mix.
internal sealed class SendScope : IDisposable
{
    private static readonly AsyncLocal<SendScope> Holder = new();
    private readonly SendScope _previous;

    private SendScope(Activity activity, string messageName, string verb)
    {
        Activity = activity;
        MessageName = messageName;
        Verb = verb;
        _previous = Holder.Value;
        Holder.Value = this;
    }

    internal static SendScope Current => Holder.Value;
    internal Activity Activity { get; }
    internal string MessageName { get; }
    internal string Verb { get; }
    internal string System { get; private set; }
    internal string Destination { get; private set; }
    internal bool Stored { get; private set; }

    internal static SendScope Begin(Activity activity, string messageName, string verb = "publish") =>
        new(activity, messageName, verb);

    // Called by a transport with the broker and the destination of the message (an exchange, a subject, a topic).
    internal static void Report(string system, string destination)
    {
        if (Holder.Value is not { } scope) return;
        scope.System = system;
        scope.Destination = destination;
        if (scope.Activity is not { } activity) return;
        activity.SetTag(FxLinkTelemetry.Tags.MessagingSystem, system);
        if (destination is not null)
        {
            activity.SetTag(FxLinkTelemetry.Tags.MessagingDestinationName, destination);
            activity.DisplayName = $"{destination} {scope.Verb}";
        }
    }

    // Called by the outbox when it keeps the message instead of sending it.
    internal static void ReportStored(Guid outboxId)
    {
        if (Holder.Value is not { } scope) return;
        scope.Stored = true;
        if (scope.Activity is not { } activity) return;
        activity.SetTag(FxLinkTelemetry.Tags.OutboxEnqueued, true);
        activity.SetTag(FxLinkTelemetry.Tags.OutboxId, outboxId.ToString("D"));
        activity.DisplayName = $"{scope.MessageName} enqueue";
        activity.AddEvent(new ActivityEvent("outbox.enqueued"));
    }

    public void Dispose() => Holder.Value = _previous;
}

// What a transport tells about a delivery: put on the context before it is consumed.
internal sealed record TransportInfo(string System, string Destination);
