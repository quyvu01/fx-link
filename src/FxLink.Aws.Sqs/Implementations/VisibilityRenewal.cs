using Amazon.SQS;
using Amazon.SQS.Model;
using Microsoft.Extensions.Logging;

namespace FxLink.Aws.Sqs.Implementations;

// Keeps a received message invisible to the other readers of the queue for as long as it is being handled. Without it a
// handler that runs longer than the visibility timeout of the queue has its message delivered to someone else while it
// is still working on it. The timeout is extended every 70% of it, and no longer than SQS allows in total.
internal sealed class VisibilityRenewal : IAsyncDisposable
{
    // SQS lets a message be invisible for 12 hours from when it was received, however often it is extended.
    internal static readonly TimeSpan MaxTotal = TimeSpan.FromHours(12);

    // What a queue gets when nothing says otherwise.
    internal const int DefaultTimeoutSeconds = 30;

    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public VisibilityRenewal(IAmazonSQS sqs, string queueUrl, string receiptHandle, string messageId,
        int timeoutSeconds, ILogger logger)
    {
        _loop = RunAsync(sqs, queueUrl, receiptHandle, messageId, Math.Max(timeoutSeconds, 2), logger, _stop.Token);
    }

    // After this the message is no longer extended, so whatever the caller does to its visibility next stands.
    public async Task StopAsync()
    {
        await _stop.CancelAsync();
        await _loop;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stop.Dispose();
    }

    private static async Task RunAsync(IAmazonSQS sqs, string queueUrl, string receiptHandle, string messageId,
        int timeoutSeconds, ILogger logger, CancellationToken token)
    {
        var every = TimeSpan.FromSeconds(timeoutSeconds * 0.7);
        var until = DateTime.UtcNow + MaxTotal;
        try
        {
            while (DateTime.UtcNow + every < until)
            {
                await Task.Delay(every, token);
                await sqs.ChangeMessageVisibilityAsync(new ChangeMessageVisibilityRequest
                {
                    QueueUrl = queueUrl, ReceiptHandle = receiptHandle, VisibilityTimeout = timeoutSeconds
                }, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is MessageNotInflightException or ReceiptHandleIsInvalidException)
        {
            // Someone else has the message now, or it was deleted: there is nothing left to keep.
            logger.LogWarning("Message {MessageId} is no longer in flight, so its visibility is not extended anymore",
                messageId);
        }
        catch (Exception ex)
        {
            // Not worth failing the handler for: the message simply becomes visible once its timeout runs out.
            logger.LogWarning(ex, "Failed to extend the visibility of message {MessageId}", messageId);
        }
    }
}
