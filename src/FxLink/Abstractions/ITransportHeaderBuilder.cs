using FxLink.Contexts;

namespace FxLink.Abstractions;

/// <summary>
/// Decides which of a message's headers are also written where the broker itself shows them (AMQP headers, NATS
/// headers, Service Bus application properties, SQS message attributes), so that tools and consumers that don't use
/// FxLink can read them without parsing the body. The body stays the source of truth: FxLink reads its own headers
/// from there, and what this builds is a copy.
/// </summary>
public interface ITransportHeaderBuilder
{
    /// <summary>
    /// The headers of <paramref name="context"/> that go onto the broker message, as text: the ids and sent time of
    /// the message, then every header it carries, then (on a dead-letter only) why it failed, as x-fault-*. What stays
    /// in the body is the large internal state of a routing slip, and the exception of a failure that is retried.
    /// </summary>
    IReadOnlyDictionary<string, string> Build(IContext context);
}
