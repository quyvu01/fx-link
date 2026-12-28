using System.Diagnostics;
using System.Text.Json;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;

namespace FxLink.Telemetry;

// The dispatcher of the outbox sends a message long after (and in another process than) the request that stored it, so
// what it sends has no parent of its own. The headers the row kept hold the trace context of the publish that stored it:
// the dispatch span goes on from it, and the publish span the sender makes is its child, so a trace runs through the
// outbox: request, enqueue, dispatch, publish, process.
internal static class OutboxTelemetry
{
    internal const string Dispatched = "dispatched";
    internal const string Failed = "failed";
    internal const string DeadLettered = "dead_lettered";
    internal const string BrokerUnavailable = "broker_unavailable";

    internal static Activity StartDispatch(OutboxMessage row)
    {
        if (!FxLinkTelemetry.Source.HasListeners()) return null;
        var activity = TracePropagation.StartFrom(HeadersOf(row), "outbox dispatch", ActivityKind.Internal);
        if (activity is null) return null;
        activity.SetTag(FxLinkTelemetry.Tags.OutboxId, row.Id.ToString("D"));
        activity.SetTag(FxLinkTelemetry.Tags.OutboxAttempt, row.AttemptCount + 1);
        activity.SetTag(FxLinkTelemetry.Tags.OutboxAgeMs, (long)(DateTime.UtcNow - row.CreatedAt).TotalMilliseconds);
        activity.SetTag(FxLinkTelemetry.Tags.MessagingConversationId, row.PartitionKey.ToString("D"));
        if (row.MessageType is { } type) activity.SetTag(FxLinkTelemetry.Tags.MessageType, TypeNameOf(type));
        return activity;
    }

    internal static void Finish(Activity activity, OutboxMessage row, OutboxOutcome outcome, long started)
    {
        if (activity is not null)
        {
            activity.SetTag(FxLinkTelemetry.Tags.OutboxResult, outcome.Result);
            if (outcome.Error is { } error) activity.RecordException(error);
        }

        if (!FxLinkMetrics.OutboxDispatched.Enabled && !FxLinkMetrics.OutboxDispatchDuration.Enabled) return;
        var tags = new TagList
        {
            { FxLinkTelemetry.Tags.OutboxResult, outcome.Result },
            { FxLinkTelemetry.Tags.MessageType, row.MessageType is { } type ? TypeNameOf(type) : null }
        };
        FxLinkMetrics.OutboxDispatched.Add(1, tags);
        FxLinkMetrics.OutboxDispatchDuration.Record(FxLinkMetrics.SecondsSince(started), tags);
    }

    private static IHeaders HeadersOf(OutboxMessage row)
    {
        if (string.IsNullOrEmpty(row.SerializedHeaders)) return null;
        try
        {
            return JsonSerializer.Deserialize<IHeaders>(row.SerializedHeaders, MessagingConstants.JsonSerializerOptions);
        }
        catch (JsonException)
        {
            return null; // the sender reports a row that cannot be read; a trace is no reason to fail here
        }
    }

    // "Namespace.Type, Assembly, Version=..." is what the row stores.
    private static string TypeNameOf(string assemblyQualifiedName)
    {
        var comma = assemblyQualifiedName.IndexOf(',');
        var name = comma < 0 ? assemblyQualifiedName : assemblyQualifiedName[..comma];
        return name.Contains('[') ? assemblyQualifiedName : name;
    }
}

internal sealed class OutboxOutcome
{
    internal string Result { get; set; } = OutboxTelemetry.Dispatched;
    internal Exception Error { get; set; }
}
