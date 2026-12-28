using System.Text.Json;
using FxLink.Serialization;

namespace FxLink.Configurators;

public static class MessagingConstants
{
    public static readonly JsonSerializerOptions JsonSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        // HeadersJsonConverter and ContextJsonConverter must come first: they're exact matches for
        // IHeaders/IContext, whereas InterfaceMessageJsonConverterFactory.CanConvert accepts ANY
        // non-corlib interface type (including these two) and would otherwise claim them first —
        // IHeaders declares methods (Get/Set/TryGetHeader), which the message-contract proxy builder
        // rejects, and IContext would serialize by its 4-member contract instead of the runtime type.
        Converters = { new HeadersJsonConverter(), new ContextJsonConverter(), new InterfaceMessageJsonConverterFactory() }
    };

    internal static readonly TimeSpan[] DefaultRetryPolicy =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8)];

    public static class Headers
    {
        public const string RetryCountKey = "x-retry-count";
        public const string DeliveryKindKey = "x-delivery-kind";
        public const string RequestSemanticsKey = "x-request-kind";
        public const string MessageRoutingKey = "x-message-routing-key";
        public const string ReplyToKey = "x-reply-to";

        // Copies of the context's own fields, written onto the broker message by ITransportHeaderBuilder.
        public const string MessageIdKey = "x-message-id";
        public const string CorrelationIdKey = "x-correlation-id";
        public const string SentTimeKey = "x-sent-time";

        // Why a message was dead-lettered, written onto the broker message by ITransportHeaderBuilder on a dead-letter
        // only. The x-exception-* headers below stay in the body, where every retry updates them.
        public const string FaultTypeKey = "x-fault-type";
        public const string FaultMessageKey = "x-fault-message";
        public const string FaultStackTraceKey = "x-fault-stacktrace";

        /// <summary>
        /// The assembly-qualified name of the message type, as an AMQP header. Unlike the Type property, a header
        /// is not limited to 255 bytes, so a closed generic type fits. RabbitMQ only: the other transports carry
        /// the same name in their own "MessageType" header or attribute.
        /// </summary>
        public const string MessageTypeKey = "x-message-type";

        // The W3C trace context (https://www.w3.org/TR/trace-context/): where the trace of a message comes from. They are
        // written on every publish when something traces, and read by the consumer, so a trace goes on through the broker.
        public const string TraceParentKey = "traceparent";
        public const string TraceStateKey = "tracestate";
        public const string BaggageKey = "baggage";

        public const string ExceptionTypeKey = "x-exception-type";
        public const string ExceptionMessageKey = "x-exception-message";
        public const string ExceptionStackTraceKey = "x-exception-stacktrace";
    }

    public static class DeliveryKinds
    {
        public const string Retry = "delivery-retry";
        public const string DeadLetter = "delivery-dead-letter";
        public const string Delay = "delivery-delay";
    }

    public static class RequestSemantics
    {
        public const string RequestAsPublisher = "request-as-publisher";
    }
}