using System.Diagnostics;
using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Delegates;
using FxLink.Extensions;
using FxLink.Telemetry;
using FxLink.Wrappers;

namespace FxLink.InternalPipelineBehaviors;

// The outermost behavior of a consume: it makes the consumer span as a child of the span of whoever published the message
// (the context is in the headers), and measures the handling. The retry and the inbox, which are inside it, tell what
// became of the delivery through ConsumeTelemetry.
internal sealed class TracingConsumerPipelineBehavior<TMessage> : IConsumerPipelineBehavior<TMessage>
    where TMessage : class
{
    private static readonly string Name = typeof(TMessage).DisplayName();

    private static readonly bool IsBatch = typeof(TMessage).IsGenericType &&
                                           typeof(TMessage).GetGenericTypeDefinition() == typeof(IBatch<>);

    public async Task ConsumeAsync(IConsumeContext<TMessage> context, ConsumerHandlerDelegate next,
        CancellationToken token = default)
    {
        var transport = context.TryGetPayload<TransportInfo>(out var info) ? info : null;
        var name = $"{transport?.Destination ?? Name} process";
        var activity = IsBatch
            ? StartBatch(context, name)
            : TracePropagation.StartFrom(context.Headers, name, ActivityKind.Consumer);
        var measuring = FxLinkMetrics.Measuring;
        if (activity is null && !measuring)
        {
            await next.Invoke(token);
            return;
        }

        var telemetry = new ConsumeTelemetry(activity);
        context.SetPayload(telemetry);
        if (activity is not null) Describe(activity, context, transport);
        var started = FxLinkMetrics.Start();
        try
        {
            await next.Invoke(token);
        }
        catch (Exception ex)
        {
            telemetry.Failed(ex, FxLinkTelemetry.Outcomes.Failure);
            throw;
        }
        finally
        {
            activity?.SetTag(FxLinkTelemetry.Tags.Outcome, telemetry.Outcome);
            if (measuring) Measure(telemetry, transport, started);
            activity?.Dispose();
        }
    }

    // A batch has no message of its own to take a trace from: it is a new trace, linked to the trace of every message in it.
    private static Activity StartBatch(IConsumeContext<TMessage> context, string name)
    {
        if (!FxLinkTelemetry.Source.HasListeners()) return null;
        var links = new List<ActivityLink>();
        if (context.Message is IEnumerable<IConsumeContext<object>> items)
            foreach (var item in items)
                if (TracePropagation.TryExtract(item.Headers, out var linked, out _))
                    links.Add(new ActivityLink(linked));
        return FxLinkTelemetry.Source.StartActivity(name, ActivityKind.Consumer, default(ActivityContext),
            links: links);
    }

    private static void Describe(Activity activity, IConsumeContext<TMessage> context, TransportInfo transport)
    {
        activity.SetTag(FxLinkTelemetry.Tags.MessagingOperationName, "process");
        activity.SetTag(FxLinkTelemetry.Tags.MessagingOperationType, "process");
        if (transport is not null)
        {
            activity.SetTag(FxLinkTelemetry.Tags.MessagingSystem, transport.System);
            if (transport.Destination is not null)
                activity.SetTag(FxLinkTelemetry.Tags.MessagingDestinationName, transport.Destination);
        }

        activity.SetTag(FxLinkTelemetry.Tags.MessageType, typeof(TMessage).FullName);
        if (context.TryGetPayload<ConsumerContextWrapped>(out var wrapped) && wrapped.ConsumerType is { } consumer)
            activity.SetTag(FxLinkTelemetry.Tags.Consumer, consumer.FullName);
        if (IsBatch)
        {
            if (context.Message is IBatch<object> batch) activity.SetTag(FxLinkTelemetry.Tags.BatchSize, batch.Length);
            return;
        }

        activity.SetTag(FxLinkTelemetry.Tags.MessagingMessageId, context.MessageId.ToString("D"));
        activity.SetTag(FxLinkTelemetry.Tags.MessagingConversationId, context.CorrelationId.ToString("D"));

        // The headers of a retry were moved off the context before this ran (CaptureDeliveryControl), so the count is read
        // from where it was kept; a delivery with a count is a retry.
        if (context.GetRetryCount() is > 0 and var retry)
        {
            activity.SetTag(FxLinkTelemetry.Tags.DeliveryKind, MessagingConstants.DeliveryKinds.Retry);
            activity.SetTag(FxLinkTelemetry.Tags.RetryCount, retry);
        }
    }

    private static void Measure(ConsumeTelemetry telemetry, TransportInfo transport, long started)
    {
        var tags = new TagList
        {
            { FxLinkTelemetry.Tags.MessagingSystem, transport?.System },
            { FxLinkTelemetry.Tags.MessagingDestinationName, transport?.Destination },
            { FxLinkTelemetry.Tags.MessageType, typeof(TMessage).FullName },
            { FxLinkTelemetry.Tags.Outcome, telemetry.Outcome }
        };
        if (telemetry.Error is { } error) tags.Add(FxLinkTelemetry.Tags.ErrorType, error.GetType().FullName);
        FxLinkMetrics.Consumed.Add(1, tags);
        FxLinkMetrics.ProcessDuration.Record(FxLinkMetrics.SecondsSince(started), tags);
    }
}
