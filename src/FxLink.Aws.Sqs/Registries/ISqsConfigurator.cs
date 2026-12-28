using Amazon;

namespace FxLink.Aws.Sqs.Registries;

public interface ISqsConfigurator
{
    void Region(RegionEndpoint region, Action<ISqsCredential> configure = null);

    // Dead-letter safety net: a message received more than this many times (ApproximateReceiveCount) is moved to that
    // queue's "{queue}-deadletter" queue instead of being handled again. The dead-letter queue is made when the first
    // message is moved to it. This is a distinct, coarser mechanism from RetryPipelineBehavior's in-process retry — it
    // only fires when the consuming process itself fails to even finish handling a delivery (crash, hang) before the
    // visibility timeout expires, or when RequeueOnFailure keeps giving the message back, not on an ordinary handler
    // exception (which RetryPipelineBehavior already owns and which still deletes the message afterward either way).
    // Defaults to 5.
    void MaxReceiveCount(int maxReceiveCount);

    /// <summary>
    /// Messages a queue's consumer handles at the same time in one instance. A queue is only asked for as many
    /// messages as there are free places, so messages that cannot be handled yet stay on the queue, visible to the
    /// other instances, instead of being held here while their visibility timeout runs. A place is free again as soon
    /// as its message is handled: a slow message does not hold up the ones received with it. Defaults to 10, which
    /// is also the most SQS gives in one receive.
    /// </summary>
    void MaxConcurrentMessages(int maxConcurrentMessages);

    /// <summary>
    /// Controls what happens to a message when an exception escapes the consumer pipeline — i.e. the
    /// retry/dead-letter mechanism itself failed (republish failed, Inbox store unreachable, ...), not a
    /// consumer exception, which <c>RetryPipelineBehavior</c> already handles. By default such a message
    /// is deleted and only logged, so it is lost. When configured, it is instead left on the queue and
    /// made visible again after <paramref name="delay"/> (rounded up to whole seconds, at most 12 hours),
    /// so it is redelivered once the dependency recovers. Each redelivery counts towards
    /// <see cref="MaxReceiveCount"/>, after which it is moved to the dead-letter queue.
    /// </summary>
    void RequeueOnFailure(TimeSpan delay);

    /// <summary>
    /// Decides which headers of a message are also written as message attributes (name, value), where a reader that
    /// does not use FxLink can see them. By default every header goes, after the message type and the reply address
    /// FxLink reads itself. A queue takes ten attributes at most: a message with more has the rest left out, with a
    /// warning, so narrow it here when the headers of your messages add up to more.
    /// </summary>
    void AllowTransportHeader(Func<string, string, bool> allow);
}
