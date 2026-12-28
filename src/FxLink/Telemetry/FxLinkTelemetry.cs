using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace FxLink.Telemetry;

/// <summary>
/// The tracing and the metrics of FxLink, for OpenTelemetry or any other listener of <see cref="ActivitySource"/> and
/// <see cref="Meter"/>. Nothing is recorded, and nothing is allocated for it, until something listens:
/// <code>
/// services.AddOpenTelemetry()
///     .WithTracing(t => t.AddSource(FxLinkTelemetry.SourceName))
///     .WithMetrics(m => m.AddMeter(FxLinkTelemetry.MeterName));
/// </code>
/// A message carries the W3C trace context (<c>traceparent</c>, <c>tracestate</c>, <c>baggage</c>) in its headers, so a
/// trace goes on from the publisher through the broker to the consumer, through the outbox, and through the retries.
/// </summary>
public static class FxLinkTelemetry
{
    public const string SourceName = "FxLink";
    public const string MeterName = "FxLink";

    private static readonly string Version = typeof(FxLinkTelemetry).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    internal static readonly ActivitySource Source = new(SourceName, Version);
    internal static readonly Meter Meter = new(MeterName, Version);

    /// <summary>The names of the tags FxLink puts on its activities and metrics.</summary>
    public static class Tags
    {
        // OpenTelemetry semantic conventions for messaging.
        public const string MessagingSystem = "messaging.system";
        public const string MessagingOperationName = "messaging.operation.name";
        public const string MessagingOperationType = "messaging.operation.type";
        public const string MessagingDestinationName = "messaging.destination.name";
        public const string MessagingMessageId = "messaging.message.id";
        public const string MessagingConversationId = "messaging.message.conversation_id";
        public const string ErrorType = "error.type";

        // OpenTelemetry semantic conventions for databases.
        public const string DbSystemName = "db.system.name";
        public const string DbOperationName = "db.operation.name";

        // FxLink's own.
        public const string MessageType = "fxlink.message.type";
        public const string Consumer = "fxlink.consumer";
        public const string DeliveryKind = "fxlink.delivery.kind";
        public const string RetryCount = "fxlink.retry.count";
        public const string DelayMs = "fxlink.publish.delay_ms";
        public const string Outcome = "fxlink.consume.outcome";
        public const string OutboxEnqueued = "fxlink.outbox.enqueued";
        public const string OutboxId = "fxlink.outbox.id";
        public const string OutboxAttempt = "fxlink.outbox.attempt";
        public const string OutboxAgeMs = "fxlink.outbox.age_ms";
        public const string OutboxResult = "fxlink.outbox.result";
        public const string Store = "fxlink.store";
        public const string RoutingSlipTrackingNumber = "fxlink.routing_slip.tracking_number";
        public const string RoutingSlipActivity = "fxlink.routing_slip.activity";
        public const string RoutingSlipResult = "fxlink.routing_slip.result";
        public const string StateMachine = "fxlink.state_machine";
        public const string StateMachineEvent = "fxlink.state_machine.event";
        public const string StateMachineInstance = "fxlink.state_machine.instance";
        public const string StateMachineStateFrom = "fxlink.state_machine.state.from";
        public const string StateMachineStateTo = "fxlink.state_machine.state.to";
        public const string BatchSize = "fxlink.batch.size";
    }

    /// <summary>The values of <see cref="Tags.Outcome"/>: how the handling of a delivery ended.</summary>
    public static class Outcomes
    {
        public const string Success = "success";
        public const string Retry = "retry";
        public const string DeadLetter = "dead_letter";
        public const string Duplicate = "duplicate";
        public const string Failure = "failure";
    }

    /// <summary>The values of <see cref="Tags.MessagingSystem"/>.</summary>
    public static class Systems
    {
        public const string InMemory = "inmemory";
        public const string RabbitMq = "rabbitmq";
        public const string Nats = "nats";
        public const string AwsSqs = "aws_sqs";
        public const string AzureServiceBus = "servicebus";
    }

    /// <summary>The names of the metrics.</summary>
    public static class Metrics
    {
        public const string SentMessages = "messaging.client.sent.messages";
        public const string ConsumedMessages = "messaging.client.consumed.messages";
        public const string PublishDuration = "messaging.publish.duration";
        public const string ProcessDuration = "messaging.process.duration";
        public const string OutboxDispatched = "fxlink.outbox.dispatched";
        public const string OutboxDispatchDuration = "fxlink.outbox.dispatch.duration";
    }
}
