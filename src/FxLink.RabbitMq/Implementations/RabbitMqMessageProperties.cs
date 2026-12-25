using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Contexts;
using RabbitMQ.Client;

namespace FxLink.RabbitMq.Implementations;

internal static class RabbitMqMessageProperties
{
    /// <summary>
    /// Fills what a publish carries besides the body: the AMQP properties that have a place for the context's own
    /// fields, and the headers ITransportHeaderBuilder lets out of the body, so that a consumer that does not use
    /// FxLink (or the management UI) can read them. FxLink itself reads the body.
    /// </summary>
    internal static BasicProperties Create(IContext context, string messageTypeName, ITransportHeaderBuilder builder,
        IDictionary<string, object> extraHeaders = null)
    {
        var headers = new Dictionary<string, object>();
        if (builder is not null)
            foreach (var (name, value) in builder.Build(context))
                headers[name] = value;
        if (extraHeaders is not null)
            foreach (var (name, value) in extraHeaders)
                headers[name] = value;
        headers[MessagingConstants.Headers.MessageTypeKey] = messageTypeName;

        var properties = new BasicProperties
        {
            MessageId = context.MessageId.ToString("D"),
            CorrelationId = context.CorrelationId.ToString(),
            ContentType = "application/json",
            Headers = headers
        };
        if (context.SentTime is { } sent)
            properties.Timestamp = new AmqpTimestamp(new DateTimeOffset(
                DateTime.SpecifyKind(sent, sent.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : sent.Kind)
                    .ToUniversalTime()).ToUnixTimeSeconds());
        return properties;
    }
}
