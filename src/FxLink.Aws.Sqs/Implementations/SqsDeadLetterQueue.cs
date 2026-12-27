using Amazon.SQS;
using Amazon.SQS.Model;
using FxLink.Implementations;
using Microsoft.Extensions.Logging;

namespace FxLink.Aws.Sqs.Implementations;

// Where the messages of one queue that were received too many times end up. The queue is made when the first of them
// is moved, so a queue whose messages are all handled costs nothing for it, and SQS's own redrive (which needs the
// dead-letter queue to exist before the queue it serves) is not used. Moving is a copy to the dead-letter queue first
// and a delete from the source after, so a failure in between leaves the message on its queue to be moved again.
internal sealed class SqsDeadLetterQueue
{
    // SQS lets a message carry ten attributes at most.
    private const int MaxAttributes = 10;
    internal const string ReasonAttribute = "x-dead-letter-reason";

    private readonly IAmazonSQS _sqs;
    private readonly string _name;
    private readonly Action<string> _created;
    private readonly ILogger _logger;
    private readonly OnceAsync _once;
    private volatile string _url;

    public SqsDeadLetterQueue(IAmazonSQS sqs, string name, Action<string> created, ILogger logger)
    {
        _sqs = sqs;
        _name = name;
        _created = created;
        _logger = logger;
        _once = new OnceAsync(async token =>
        {
            var queue = await _sqs.CreateQueueAsync(new CreateQueueRequest { QueueName = _name }, token);
            _url = queue.QueueUrl;
            _created(queue.QueueUrl);
        });
    }

    public async Task MoveAsync(string sourceQueueUrl, Message message, int receiveCount, CancellationToken token)
    {
        await _once.EnsureAsync(token);

        var attributes = message.MessageAttributes?.ToDictionary(a => a.Key, a => a.Value) ??
                         new Dictionary<string, MessageAttributeValue>();
        if (attributes.Count < MaxAttributes)
            attributes[ReasonAttribute] = new MessageAttributeValue
            {
                DataType = "String", StringValue = $"Received {receiveCount} times without being handled"
            };

        try
        {
            await _sqs.SendMessageAsync(new SendMessageRequest
            {
                QueueUrl = _url, MessageBody = message.Body, MessageAttributes = attributes
            }, token);
        }
        catch (QueueDoesNotExistException)
        {
            // Removed since it was made: the next message makes it again.
            _once.Reset();
            throw;
        }

        // Not cancelled with the host: once copied, the message must leave its queue or it is moved twice.
        await _sqs.DeleteMessageAsync(sourceQueueUrl, message.ReceiptHandle, CancellationToken.None);
        _logger.LogWarning("Message {MessageId} was received {ReceiveCount} times; moved to {DeadLetterQueue}",
            message.MessageId, receiveCount, _name);
    }
}
