using System.Diagnostics;
using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Delegates;
using FxLink.Telemetry;

namespace FxLink.InternalPipelineBehaviors;

// The outermost behavior of a publish: it makes the producer span, writes the trace context onto the headers (before the
// outbox serializes them, so a stored message carries it), and measures the publish. The transport reports its name and
// the destination through SendScope when the message reaches it.
internal sealed class TracingPublisherPipelineBehavior<TMessage> : IPublisherPipelineBehavior<TMessage>
    where TMessage : class
{
    private static readonly string Name = typeof(TMessage).DisplayName();

    public async Task PublishAsync(IPublishContext<TMessage> context, PublisherHandlerDelegate next,
        CancellationToken token = default)
    {
        var activity = FxLinkTelemetry.Source.StartActivity($"{Name} publish", ActivityKind.Producer);
        var measuring = FxLinkMetrics.Measuring;
        if (activity is not null) Describe(activity, context);
        TracePropagation.Inject(activity, context.Headers);
        if (activity is null && !measuring)
        {
            await next.Invoke(token);
            return;
        }

        using var scope = SendScope.Begin(activity, Name);
        var started = FxLinkMetrics.Start();
        Exception failure = null;
        try
        {
            await next.Invoke(token);
        }
        catch (Exception ex)
        {
            failure = ex;
            activity.RecordException(ex);
            throw;
        }
        finally
        {
            if (measuring) Measure(scope, failure, started);
            activity?.Dispose();
        }
    }

    private static void Describe(Activity activity, IPublishContext<TMessage> context)
    {
        activity.SetTag(FxLinkTelemetry.Tags.MessagingOperationName, "publish");
        activity.SetTag(FxLinkTelemetry.Tags.MessagingOperationType, "send");
        activity.SetTag(FxLinkTelemetry.Tags.MessagingMessageId, context.MessageId.ToString("D"));
        activity.SetTag(FxLinkTelemetry.Tags.MessagingConversationId, context.CorrelationId.ToString("D"));
        activity.SetTag(FxLinkTelemetry.Tags.MessageType, typeof(TMessage).FullName);
        if (context.Headers.Get<string>(MessagingConstants.Headers.DeliveryKindKey) is { Length: > 0 } kind)
            activity.SetTag(FxLinkTelemetry.Tags.DeliveryKind, kind);
        if (context.Headers.Get<int>(MessagingConstants.Headers.RetryCountKey) is > 0 and var retry)
            activity.SetTag(FxLinkTelemetry.Tags.RetryCount, retry);
        if (context.DelayTime is { } delay)
            activity.SetTag(FxLinkTelemetry.Tags.DelayMs, (long)delay.TotalMilliseconds);
    }

    private static void Measure(SendScope scope, Exception failure, long started)
    {
        var tags = new TagList
        {
            { FxLinkTelemetry.Tags.MessagingSystem, scope.System },
            { FxLinkTelemetry.Tags.MessagingDestinationName, scope.Destination },
            { FxLinkTelemetry.Tags.MessageType, typeof(TMessage).FullName }
        };
        if (failure is not null) tags.Add(FxLinkTelemetry.Tags.ErrorType, failure.GetType().FullName);
        FxLinkMetrics.Sent.Add(1, tags);
        FxLinkMetrics.PublishDuration.Record(FxLinkMetrics.SecondsSince(started), tags);
    }
}
