using System.Collections.Concurrent;
using System.Text.Json;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using FxLink.Abstractions;
using FxLink.Implementations;
using FxLink.Aws.Sqs.Abstractions;
using FxLink.Aws.Sqs.Extensions;
using FxLink.Aws.Sqs.Registries;
using FxLink.Registries;
using FxLink.Statics;
using FxLink.Supervision;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FxLink.Aws.Sqs.Implementations;

internal sealed class SqsClient(
    ISqsConnection sqsConnection,
    IMessageKeys messageKeys,
    IServiceProvider serviceProvider,
    ISqsConfiguration sqsConfiguration)
    : IMessageBrokerConnector, ISqsClient
{
    private readonly ILogger<SqsClient> _logger = serviceProvider.GetRequiredService<ILogger<SqsClient>>();

    private readonly MessageTypeResolver _messageTypeResolver =
        serviceProvider.GetRequiredService<MessageTypeResolver>();

    private readonly IInMemoryResponseSetter _responseSetter =
        serviceProvider.GetRequiredService<IInMemoryResponseSetter>();

    private readonly ReadySignal _ready = new();

    // Told what each call to AWS came to, so the outbox waits through an outage instead of counting failed sends
    // against its messages. Null when the host registered none.
    private readonly IBrokerConnectionMonitor _monitor = serviceProvider.GetService<IBrokerConnectionMonitor>();

    // Publishing goes to SNS and receiving to SQS: two services that can be down one without the other. A receive that
    // works therefore says nothing about a publish that does not, so it only lifts an outage that a receive reported.
    private volatile bool _receiveReportedOutage;

    private void ReceiveFailed(Exception ex)
    {
        if (!SqsFailures.IsBrokerUnavailable(ex)) return;
        _receiveReportedOutage = true;
        _monitor?.ReportDisconnected(ex);
    }

    private void ReceiveSucceeded()
    {
        if (!_receiveReportedOutage) return;
        _receiveReportedOutage = false;
        _monitor?.ReportConnected();
    }

    // Populated by StartAsync, read by PublishAsync/the poll loop below — one SNS topic per
    // message type is the fan-out point (mirrors RabbitMq's fanout exchange), one SQS queue per
    // consumer type is what each poll loop reads from.
    private readonly ConcurrentDictionary<(Type MessageType, string Destination), string> _topicArnsByMessageType = new();

    // This instance's own queues (see IInstanceConsumer) and their subscriptions, removed in StopAsync:
    // SQS has nothing that deletes a queue by itself, nor the subscriptions pointing at a deleted queue.
    private readonly ConcurrentDictionary<string, bool> _instanceQueueUrls = new();
    private readonly ConcurrentDictionary<string, bool> _instanceSubscriptionArns = new();

    // Every queue subscribed to a given message type's topic — the fan-out set a delayed publish
    // (see SqsDelayMessageProvider) has to reconstruct by hand, since it can't go through SNS.
    private readonly Dictionary<(Type MessageType, string Destination), List<string>> _queueUrlsByMessageType = new();

    // Unique per process instance (see StartAsync) — unlike a consumer queue, nothing else should
    // ever read from or know about this one, so it's created fresh on every start and deleted in
    // StopAsync rather than being a stable, well-known name.
    private string _replyQueueUrl;

    public string ReplyQueueUrl => _replyQueueUrl ?? throw new InvalidOperationException(
        "The reply queue isn't ready yet — StartAsync must run before a request can be sent.");

    public Task StartAsync(CancellationToken cancellationToken = default) =>
        _monitor.ObserveStartAsync(() => StartCoreAsync(cancellationToken), SqsFailures.IsBrokerUnavailable, cancellationToken);

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        _ready.Reset();
        // These three persist on this instance across restarts (the supervisor re-invokes
        // StartAsync on the same singleton) — without clearing them first, a restart would
        // append the same queue URL onto _queueUrlsByMessageType's lists again, duplicating the
        // delayed-publish fan-out set (see GetQueueUrlsForMessageType).
        _topicArnsByMessageType.Clear();
        _queueUrlsByMessageType.Clear();

        var messageKeyMap = messageKeys.GetMessageKeys(); // messageType -> consumerTypes[]

        // One topic per message type — declared before any queue subscribes to it below. A Uri-addressed
        // message has one per destination instead of a shared one (see DestinationOf).
        foreach (var (messageType, consumerTypes) in messageKeyMap)
        {
            foreach (var destination in consumerTypes.Select(c => DestinationOf(c, messageType)).Distinct())
            {
                if (ConsumerDestinations.IsAddressedStep(messageType) && destination is null) continue;
                var topicName = ResolveTopicName(messageType, destination);
                var topic = await sqsConnection.Sns.CreateTopicAsync(topicName, cancellationToken);
                _topicArnsByMessageType[(messageType, destination)] = topic.TopicArn;
            }
        }

        // Invert messageType -> consumerTypes[] into consumerType -> messageTypes it consumes,
        // so each queue only subscribes to the topics it actually needs.
        var messageTypesByConsumerType = messageKeyMap
            .SelectMany(kv => kv.Value.Select(consumerType => (consumerType, messageType: kv.Key)))
            .GroupBy(x => x.consumerType, x => x.messageType);

        // Loops started here must die with this StartAsync call, not just with the host: unlike
        // RabbitMqClient (where StopAsync closing the shared connection cascades into closing every
        // channel), StopAsync here only deletes the reply queue — it never touches the shared
        // ISqsConnection.Sqs client the poll loops below read from. Without this, a StartAsync call
        // that throws partway through (e.g. the second consumer's CreateQueueAsync fails) would
        // leave the first consumer's PollLoopAsync running forever on the never-cancelled
        // cancellationToken, and the supervisor's restart would start a second poller for the same
        // queue alongside it.
        using var loopsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var loops = new List<Task>();

        try
        {
            foreach (var group in messageTypesByConsumerType)
            {
                var consumerType = group.Key;
                var endpoint = ResolveEndpoint(consumerType);
                var queueName = ResolveQueueName(consumerType, endpoint);
                var queue = await sqsConnection.Sqs.CreateQueueAsync(
                    new CreateQueueRequest { QueueName = queueName }, cancellationToken);
                var queueUrl = queue.QueueUrl;
                // SQS cannot delete a queue once it is idle, so one that is temporary goes when this instance stops.
                // For an AutoDeleteOnIdle endpoint that is shared with other instances, that takes the queue from them too.
                var perInstance = typeof(IInstanceConsumer).IsAssignableFrom(consumerType) ||
                                  endpoint is { IsAutoDelete: true };
                if (perInstance) _instanceQueueUrls.TryAdd(queueUrl, true);

                var queueArn = await GetQueueArnAsync(queueUrl, cancellationToken);
                // An activity registered for a Uri reads its own destination's topic only — the shared
                // DynamicRoutingMessage topic would hand it every other activity's steps.
                var messageTypes = group
                    .Where(t => !ConsumerDestinations.IsAddressedStep(t) || DestinationOf(consumerType, t) is not null)
                    .ToArray();
                var topicArns = messageTypes
                    .Select(t => _topicArnsByMessageType[(t, DestinationOf(consumerType, t))]).ToArray();

                foreach (var messageType in messageTypes)
                {
                    var key = (messageType, DestinationOf(consumerType, messageType));
                    if (!_queueUrlsByMessageType.TryGetValue(key, out var queueUrls))
                        _queueUrlsByMessageType[key] = queueUrls = [];
                    queueUrls.Add(queueUrl);
                }

                await AllowTopicsToPublishToQueueAsync(queueUrl, queueArn, topicArns, cancellationToken);
                foreach (var topicArn in topicArns)
                {
                    var subscriptionArn = await SubscribeQueueToTopicAsync(topicArn, queueArn, cancellationToken);
                    if (perInstance) _instanceSubscriptionArns.TryAdd(subscriptionArn, true);
                }

                // Made when the first message is moved to it, and removed with the instance like the queue it serves.
                var deadLetterQueue = new SqsDeadLetterQueue(sqsConnection.Sqs, queueName.DeadLetterQueueName(),
                    url =>
                    {
                        if (perInstance) _instanceQueueUrls.TryAdd(url, true);
                    }, _logger);

                loops.Add(PollLoopAsync(queueUrl, consumerType, messageTypes, deadLetterQueue, loopsCts.Token));
            }

            // Per-instance reply queue for request/response — unique name so replies can never be
            // misdelivered to a different instance's poller (see ISqsClient.ReplyQueueUrl).
            var replyQueueName = SqsNamingExtensions.Sanitize($"reply-{Guid.NewGuid():N}");
            var replyQueue = await sqsConnection.Sqs.CreateQueueAsync(
                new CreateQueueRequest { QueueName = replyQueueName }, cancellationToken);
            _replyQueueUrl = replyQueue.QueueUrl;
            loops.Add(ReplyPollLoopAsync(_replyQueueUrl, loopsCts.Token));

            // Run until StopAsync/host shutdown cancels this token — same contract as
            // RabbitMqClient.StartAsync (see IMessageBrokerConnector.StartAsync's doc comment).
            _ready.Set();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        finally
        {
            await loopsCts.CancelAsync();
            try
            {
                await Task.WhenAll(loops);
            }
            catch
            {
                // Loops only ever end by cancellation; nothing left to report.
            }
        }
    }

    public Task ReadyAsync(CancellationToken cancellationToken = default) => _ready.WaitAsync(cancellationToken);

    // A message type can override its SNS topic name via IMessageDefinition<TMessage>'s
    // MessageConfigurator.Name(...) — same mechanism RabbitMqClient.GetExchangeName uses. Unlike
    // that method, an IMessageDefinition<TMessage> registered without a name explicitly set (e.g.
    // one that only calls UseRawJsonSerializer()) falls back to the type-based default here
    // instead of resolving to a blank/null topic name.
    // The normalized destination a consumer reads a message type on: null for an ordinary message type, the Uri an
    // activity was registered under.
    private string DestinationOf(Type consumerType, Type messageType) =>
        ConsumerDestinations.Of(serviceProvider, consumerType, messageType);

    public string GetTopicName(Type messageType, string destination = null) =>
        ResolveTopicName(messageType, destination);

    private string ResolveTopicName(Type messageType, string destination = null)
    {
        var messageDefinition = serviceProvider.GetService(typeof(IMessageDefinition<>)
            .MakeGenericType(messageType)) as IMessageDefinition;
        var customName = messageDefinition?.MessageConfigurator.GetName();
        var name = customName is { Length: > 0 }
            ? SqsNamingExtensions.SanitizeTopic(customName)
            : messageType.GetTopicName();
        return destination is null ? name : SqsNamingExtensions.SanitizeTopic($"{name}-{destination}");
    }

    // A consumer can override its SQS queue name via IConsumerConfigurator<TConsumer>.ReceiveEndpoint(...).
    private IConsumerEndpointConfigurator ResolveEndpoint(Type consumerType) =>
        ((IConsumerConfiguratorResolver)serviceProvider
            .GetRequiredService(typeof(IConsumerConfiguratorResolver<>).MakeGenericType(consumerType)))
        .Resolve<IConsumerEndpointConfigurator>();

    private string ResolveQueueName(Type consumerType, IConsumerEndpointConfigurator endpoint)
    {
        var queueName = endpoint is null
            ? consumerType.GetQueueName()
            : SqsNamingExtensions.SanitizeQueue(EndpointName.Of(endpoint.Endpoint));
        if (!typeof(IInstanceConsumer).IsAssignableFrom(consumerType)) return queueName;

        var instanceId = serviceProvider.GetRequiredService<ServiceInstanceIdentity>().Id;
        return SqsNamingExtensions.SanitizeQueue($"{queueName}-{instanceId:N}");
    }

    private async Task<string> GetQueueArnAsync(string queueUrl, CancellationToken token)
    {
        var response = await sqsConnection.Sqs.GetQueueAttributesAsync(queueUrl,
            [QueueAttributeName.QueueArn], token);
        return response.QueueARN;
    }

    // SNS won't be able to deliver to the queue without this — a subscription can be "confirmed"
    // while every publish still silently fails, because SendMessage is denied by the queue's own
    // access policy (separate from any IAM role policy) until SNS is explicitly allowed in.
    private async Task AllowTopicsToPublishToQueueAsync(string queueUrl, string queueArn, string[] topicArns,
        CancellationToken token)
    {
        var policy = new
        {
            Version = "2012-10-17",
            Statement = new[]
            {
                new
                {
                    Effect = "Allow",
                    Principal = new { Service = "sns.amazonaws.com" },
                    Action = "sqs:SendMessage",
                    Resource = queueArn,
                    Condition = new Dictionary<string, object>
                    {
                        ["ArnEquals"] = new Dictionary<string, object> { ["aws:SourceArn"] = topicArns }
                    }
                }
            }
        };

        await sqsConnection.Sqs.SetQueueAttributesAsync(queueUrl,
            new Dictionary<string, string> { [QueueAttributeName.Policy] = JsonSerializer.Serialize(policy) },
            token);
    }

    private async Task<string> SubscribeQueueToTopicAsync(string topicArn, string queueArn, CancellationToken token)
    {
        // Idempotent: SNS returns the existing SubscriptionArn if this (topic, protocol, endpoint)
        // combination already exists, so it's safe to call on every StartAsync.
        var subscribeResponse = await sqsConnection.Sns.SubscribeAsync(new SubscribeRequest
        {
            TopicArn = topicArn,
            Protocol = "sqs",
            Endpoint = queueArn
        }, token);

        // Without this, SQS receives the message wrapped in an SNS envelope (Type/MessageId/
        // TopicArn/Message/...) instead of the raw payload FxLink published — the consume path
        // would have to unwrap an extra JSON layer that doesn't exist on the RabbitMq transport.
        await sqsConnection.Sns.SetSubscriptionAttributesAsync(subscribeResponse.SubscriptionArn,
            "RawMessageDelivery", "true", token);

        return subscribeResponse.SubscriptionArn;
    }

    // SQS has no push-based consume like AMQP's BasicConsumeAsync — this long-polls the queue
    // in a loop instead. One loop per consumer type/queue, all started from StartAsync.
    //
    // A message is only asked for when there is a place to handle it (MaxConcurrentMessages), so what cannot be handled
    // yet stays on the queue for the other instances, instead of sitting here while its visibility timeout runs. A place
    // is given back as soon as its message is done, so the next receive does not wait for the slowest of the last.
    private async Task PollLoopAsync(string queueUrl, Type consumerType, Type[] messageTypes,
        SqsDeadLetterQueue deadLetterQueue, CancellationToken token)
    {
        var visibilityTimeout = await VisibilityTimeoutOfAsync(queueUrl, token);
        var places = Math.Max(1, sqsConfiguration.MaxConcurrentMessages);
        using var slots = new SemaphoreSlim(places, places);
        try
        {
            while (!token.IsCancellationRequested)
            {
                int free;
                try
                {
                    free = await TakeFreeSlotsAsync(slots, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                ReceiveMessageResponse response;
                try
                {
                    response = await sqsConnection.Sqs.ReceiveMessageAsync(new ReceiveMessageRequest
                    {
                        QueueUrl = queueUrl,
                        MaxNumberOfMessages = free,
                        WaitTimeSeconds = 20, // long-poll — avoids hammering SQS with empty receives
                        MessageAttributeNames = ["All"], // must opt in, or MessageAttributes comes back empty
                        AttributeNames = ["ApproximateReceiveCount"] // how many times it was received, to move it when too many
                    }, token);
                }
                catch (OperationCanceledException)
                {
                    slots.Release(free);
                    return;
                }
                catch (Exception ex)
                {
                    slots.Release(free);
                    ReceiveFailed(ex);

                    // A transient AWS API failure must not silently kill this fire-and-forget loop
                    // forever — log and retry after a short delay instead.
                    _logger.LogWarning(ex, "ReceiveMessage failed for queue {QueueUrl}; retrying", queueUrl);
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    continue;
                }

                ReceiveSucceeded();

                // AWSSDK 4 leaves an empty collection null instead of empty.
                var received = response.Messages is { Count: > 0 } messages ? messages : null;
                // Places taken for messages that did not come.
                if (free > (received?.Count ?? 0)) slots.Release(free - (received?.Count ?? 0));
                if (received is null) continue;

                foreach (var message in received)
                    _ = HandleAsync(queueUrl, message, consumerType, messageTypes, visibilityTimeout, deadLetterQueue,
                        slots, token);
            }
        }
        finally
        {
            // What is being handled finishes (or gives up on the token) before the loop is over.
            for (var i = 0; i < places; i++) await slots.WaitAsync(CancellationToken.None);
        }
    }

    // Waits for a free place, then takes as many more as are free right now, up to what one receive can give.
    private static async Task<int> TakeFreeSlotsAsync(SemaphoreSlim slots, CancellationToken token)
    {
        await slots.WaitAsync(token);
        var taken = 1;
        while (taken < MaxReceiveBatch && slots.Wait(0)) taken++;
        return taken;
    }

    private const int MaxReceiveBatch = 10; // what SQS gives in one ReceiveMessage

    private async Task HandleAsync(string queueUrl, Message message, Type consumerType, Type[] messageTypes,
        int visibilityTimeout, SqsDeadLetterQueue deadLetterQueue, SemaphoreSlim slots, CancellationToken token)
    {
        try
        {
            await ProcessAndDeleteAsync(queueUrl, message, consumerType, messageTypes, visibilityTimeout,
                deadLetterQueue, token);
        }
        catch (OperationCanceledException)
        {
            // Stopping: the message is not deleted, so it is received again.
        }
        catch (Exception ex)
        {
            // Not deleted either, so it is received again when its visibility timeout is over.
            _logger.LogError(ex, "Failed to finish handling message {MessageId} of {QueueUrl}", message.MessageId,
                queueUrl);
        }
        finally
        {
            slots.Release();
        }
    }

    // What the queue gives a handler before another reader may receive the message. Read once per loop: a queue that
    // cannot be asked is treated as having the default.
    private async Task<int> VisibilityTimeoutOfAsync(string queueUrl, CancellationToken token)
    {
        try
        {
            var response = await sqsConnection.Sqs.GetQueueAttributesAsync(queueUrl,
                [QueueAttributeName.VisibilityTimeout], token);
            return response.VisibilityTimeout > 0 ? response.VisibilityTimeout : VisibilityRenewal.DefaultTimeoutSeconds;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not read the visibility timeout of {QueueUrl}; assuming {Default} seconds",
                queueUrl, VisibilityRenewal.DefaultTimeoutSeconds);
            return VisibilityRenewal.DefaultTimeoutSeconds;
        }
    }

    private async Task ProcessAndDeleteAsync(string queueUrl, Message message, Type consumerType,
        Type[] messageTypes, int visibilityTimeout, SqsDeadLetterQueue deadLetterQueue, CancellationToken token)
    {
        // Received more often than MaxReceiveCount allows: a delivery that never got to finish (a crash, a hang, a
        // handler outlasting its visibility timeout) or that RequeueOnFailure keeps giving back. Handling it once more
        // would only repeat that, so it goes to the dead-letter queue instead.
        if (ReceiveCountOf(message) is var receiveCount && receiveCount > sqsConfiguration.MaxReceiveCount)
        {
            try
            {
                await deadLetterQueue.MoveAsync(queueUrl, message, receiveCount, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Left on the queue: it is received again and moved then.
                _logger.LogError(ex, "Failed to move message {MessageId} to the dead-letter queue", message.MessageId);
            }

            return;
        }

        // Extended while the handler runs, and stopped before the message is deleted or its visibility is set for a
        // redelivery, so that a late extension cannot undo either.
        await using var renewal = new VisibilityRenewal(sqsConnection.Sqs, queueUrl, message.ReceiptHandle,
            message.MessageId, visibilityTimeout, _logger);
        try
        {
            var messageTypeName = message.MessageAttributes?.TryGetValue("MessageType", out var attribute) is true
                ? attribute.StringValue
                : null;
            if (ResolveConsumedMessageType(messageTypeName, messageTypes) is { } messageType)
            {
                var connector = (AbstractSqsConnector)serviceProvider.GetRequiredService(
                    typeof(IClientConnector<>).MakeGenericType(messageType));
                await connector.ProcessMessageReceivedAsync(message, consumerType, token);
            }
            else
                // Redelivering it would never change the outcome — delete it below, but make the drop visible.
                _logger.LogWarning(
                    "Dropping message {MessageId} with no matching consumer. Queue={QueueUrl} MessageType={MessageType}",
                    message.MessageId, queueUrl, messageTypeName);
        }
        catch (Exception ex)
        {
            // RetryPipelineBehavior already owns retry/dead-letter handling and never rethrows in
            // the normal case — reaching here means that mechanism itself failed.
            _logger.LogCritical(ex, "Unhandled exception escaped the consumer pipeline for message {MessageId}",
                message.MessageId);

            // With RequeueOnFailure configured, leave it on the queue so it's redelivered once the
            // dependency recovers; RedrivePolicy's MaxReceiveCount bounds the loop. Otherwise delete it
            // below to avoid an uncontrolled redelivery loop; the failure is then only visible via this log.
            if (sqsConfiguration.RequeueOnFailureDelay is { } requeueDelay)
            {
                await renewal.StopAsync();
                await RequeueAfterDelayAsync(queueUrl, message, requeueDelay);
                return;
            }
        }

        await renewal.StopAsync();
        // Deliberately CancellationToken.None: a message that was already successfully
        // processed must still be deleted even if the caller's token just got cancelled —
        // losing the delete here would mean reprocessing it from scratch on restart.
        await sqsConnection.Sqs.DeleteMessageAsync(queueUrl, message.ReceiptHandle, CancellationToken.None);
    }

    private static int ReceiveCountOf(Message message) =>
        message.Attributes is not null && message.Attributes.TryGetValue("ApproximateReceiveCount", out var value) &&
        int.TryParse(value, out var count)
            ? count
            : 0;

    // The queue belongs to one consumer, so only the message types it consumes are candidates. The
    // MessageType attribute comes from whoever could send to the queue, so it goes through the
    // MessageTypeResolver allow-list (never Type.GetType); when it's missing or unknown and the queue
    // carries a single message type, the queue itself already says what the message is.
    private Type ResolveConsumedMessageType(string messageTypeName, Type[] messageTypes)
    {
        if (_messageTypeResolver.Resolve(messageTypeName) is { } resolved)
            return Array.IndexOf(messageTypes, resolved) >= 0 ? resolved : null;
        return messageTypes.Length == 1 ? messageTypes[0] : null;
    }

    // Sets the message's visibility timeout to the delay instead of deleting it, so SQS makes it
    // visible again on its own. If that call fails too, the message still reappears once its current
    // visibility timeout expires, so it isn't lost either way.
    private async Task RequeueAfterDelayAsync(string queueUrl, Message message, TimeSpan delay)
    {
        try
        {
            await sqsConnection.Sqs.ChangeMessageVisibilityAsync(new ChangeMessageVisibilityRequest
            {
                QueueUrl = queueUrl,
                ReceiptHandle = message.ReceiptHandle,
                VisibilityTimeout = (int)Math.Ceiling(delay.TotalSeconds)
            }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to change visibility of message {MessageId}; it is redelivered " +
                                   "when its current visibility timeout expires", message.MessageId);
        }
    }

    // Same long-poll shape as PollLoopAsync, but for this instance's own reply queue — every
    // message on it is a response to one of THIS instance's own outstanding requests, dispatched
    // via ProcessResponseMessageAsync instead of ProcessMessageReceivedAsync (no consumerType,
    // no IConsumerConnector<TMessage> — it completes an in-process await instead).
    private async Task ReplyPollLoopAsync(string queueUrl, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            ReceiveMessageResponse response;
            try
            {
                response = await sqsConnection.Sqs.ReceiveMessageAsync(new ReceiveMessageRequest
                {
                    QueueUrl = queueUrl,
                    MaxNumberOfMessages = 10,
                    WaitTimeSeconds = 20,
                    MessageAttributeNames = ["All"]
                }, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                ReceiveFailed(ex);
                _logger.LogWarning(ex, "ReceiveMessage failed for reply queue {QueueUrl}; retrying", queueUrl);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            ReceiveSucceeded();

            // AWSSDK 4 leaves an empty collection null instead of empty.
            if (response.Messages is not { Count: > 0 }) continue;

            await Task.WhenAll(response.Messages.Select(message =>
                ProcessAndDeleteResponseAsync(queueUrl, message, token)));
        }
    }

    private async Task ProcessAndDeleteResponseAsync(string queueUrl, Message message, CancellationToken token)
    {
        try
        {
            if (message.MessageAttributes?.TryGetValue("MessageType", out var attribute) is true &&
                attribute.StringValue is { Length: > 0 } messageTypeName)
            {
                // Only a Result<TResponse> some request in this process is waiting on — never Type.GetType.
                if (_responseSetter.ResolveResultType(messageTypeName) is { } resultType)
                {
                    var connector = (AbstractSqsConnector)serviceProvider.GetRequiredService(
                        typeof(IClientConnector<>).MakeGenericType(resultType));
                    await connector.ProcessResponseMessageAsync(message, token);
                }
            }
        }
        catch (Exception ex)
        {
            // Mirrors ProcessAndDeleteAsync's reasoning: whoever was waiting on this response has
            // its own timeout (Requester<TRequest>'s own CancelAfter), so there's nothing useful
            // to retry here — just make the failure visible and move on.
            _logger.LogCritical(ex, "Unhandled exception processing a response message {MessageId}",
                message.MessageId);
        }
        finally
        {
            await sqsConnection.Sqs.DeleteMessageAsync(queueUrl, message.ReceiptHandle, CancellationToken.None);
        }
    }

    // A publisher creates the topic, so publishing a message nobody consumes is not an
    // error. CreateTopic returns the existing topic when there is one.
    public async ValueTask<string> GetOrCreateTopicArnAsync(Type messageType, string destination = null,
        CancellationToken token = default)
    {
        var key = (messageType, destination);
        if (_topicArnsByMessageType.TryGetValue(key, out var topicArn)) return topicArn;
        var topic = await _monitor.RunAsync(
            () => sqsConnection.Sns.CreateTopicAsync(ResolveTopicName(messageType, destination), token),
            SqsFailures.IsBrokerUnavailable);
        return _topicArnsByMessageType.GetOrAdd(key, topic.TopicArn);
    }

    public IReadOnlyList<string> GetQueueUrlsForMessageType(Type messageType, string destination = null) =>
        _queueUrlsByMessageType.GetValueOrDefault((messageType, destination), []);

    public Task PublishAsync(string topicArn, string messageBody, string messageTypeName,
        string replyToQueueUrl = null, IReadOnlyDictionary<string, string> headers = null,
        CancellationToken token = default)
    {
        // The message type is read back on receive to resolve which IClientConnector<TMessage>/IConsumerConnector<TMessage>
        // to dispatch into, and survives SNS->SQS delivery because RawMessageDelivery is enabled on every
        // subscription (see SubscribeQueueToTopicAsync). The headers are for readers that do not use FxLink.
        var attributes = SqsMessageAttributes.Create(messageTypeName, replyToQueueUrl, headers,
            serviceProvider.GetService<ISqsConfiguration>()?.AllowTransportHeader, _logger)
            .ToDictionary(a => a.Key, a => new Amazon.SimpleNotificationService.Model.MessageAttributeValue
                { DataType = "String", StringValue = a.Value });

        return _monitor.RunAsync(() => sqsConnection.Sns.PublishAsync(new PublishRequest
        {
            TopicArn = topicArn,
            Message = messageBody,
            MessageAttributes = attributes
        }, token), SqsFailures.IsBrokerUnavailable);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        // The regular per-consumer queues are stable, well-known names meant to outlive this instance (other
        // instances of the same consumer type still read from them). What is unique to this instance goes:
        // the reply queue, and the queues of its instance consumers with their subscriptions.
        // CancellationToken.None deliberately — a shutdown-cancelled token must not abort the deletes, or
        // they leak in the AWS account for good.
        foreach (var subscriptionArn in _instanceSubscriptionArns.Keys)
            await DeleteQuietlyAsync(
                () => sqsConnection.Sns.UnsubscribeAsync(subscriptionArn, CancellationToken.None), subscriptionArn);

        var queueUrls = _instanceQueueUrls.Keys.Concat(_replyQueueUrl is null ? [] : [_replyQueueUrl]).ToArray();
        foreach (var queueUrl in queueUrls)
            await DeleteQuietlyAsync(
                () => sqsConnection.Sqs.DeleteQueueAsync(queueUrl, CancellationToken.None), queueUrl);

        _instanceSubscriptionArns.Clear();
        _instanceQueueUrls.Clear();
    }

    private async Task DeleteQuietlyAsync(Func<Task> delete, string resource)
    {
        try
        {
            await delete();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete {Resource} on shutdown", resource);
        }
    }
}
