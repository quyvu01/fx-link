using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Azure.Messaging.ServiceBus;
using FxLink.Abstractions;
using FxLink.Azure.ServiceBus.Abstractions;
using FxLink.Azure.ServiceBus.Constants;
using FxLink.Azure.ServiceBus.Registries;
using FxLink.Azure.ServiceBus.Topology;
using FxLink.Supervision;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FxLink.Azure.ServiceBus.Implementations;

internal sealed class ServiceBusTransportClient(
    IServiceBusConnectionProvider connection,
    ServiceBusTopologyBuilder topologyBuilder,
    ServiceBusProvisioner provisioner,
    IServiceProvider serviceProvider,
    IServiceBusConfiguration configuration)
    : IMessageBrokerConnector, IServiceBusMessagingClient
{
    private readonly ILogger<ServiceBusTransportClient> _logger =
        serviceProvider.GetService<ILogger<ServiceBusTransportClient>>();

    private readonly IInMemoryResponseSetter _responseSetter =
        serviceProvider.GetRequiredService<IInMemoryResponseSetter>();

    private readonly ConcurrentDictionary<string, ServiceBusSender> _senders = new();
    private readonly ConcurrentDictionary<(Type MessageType, string Destination), string> _topicNamesByMessageType = new();
    private readonly ReadySignal _ready = new();


    // Told what each call to Service Bus came to, so the outbox waits through an outage instead of counting failed
    // sends against its messages. Null when the host registered none.
    private readonly IBrokerConnectionMonitor _monitor = serviceProvider.GetService<IBrokerConnectionMonitor>();

    private readonly ConcurrentDictionary<string, bool> _knownTopics = new();

    private int _fatalErrors;

    public string ReplyQueueName => configuration.ReplyQueueName;

    // Unique per process instance and never shared: only this instance's requests name it, and only this instance
    // accepts the session.
    public string ReplySessionId { get; } = Guid.NewGuid().ToString("N");

    public Task StartAsync(CancellationToken cancellationToken = default) =>
        _monitor.ObserveStartAsync(() => StartCoreAsync(cancellationToken), ServiceBusFailures.IsBrokerUnavailable, cancellationToken);

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        _ready.Reset();
        var topology = topologyBuilder.Build();
        if (configuration.AutoProvision)
            await provisioner.ProvisionAsync(topology, cancellationToken);

        var fault = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fatalErrors = 0;
        var processors = new List<ServiceBusProcessor>();
        ServiceBusSessionProcessor replyProcessor = null;

        try
        {
            foreach (var topic in topology.Topics)
            foreach (var subscription in topic.Subscriptions)
            {
                var processor = connection.Client.CreateProcessor(topic.Name, subscription.Name,
                    new ServiceBusProcessorOptions
                    {
                        // Settled explicitly after the pipeline — see HandleAsync.
                        AutoCompleteMessages = false,
                        ReceiveMode = ServiceBusReceiveMode.PeekLock,
                        MaxConcurrentCalls = configuration.MaxConcurrentCalls,
                        PrefetchCount = configuration.PrefetchCount,
                        MaxAutoLockRenewalDuration = configuration.MaxAutoLockRenewalDuration
                    });
                // The topic a subscription hangs off fixes the message type, so consumed messages are dispatched by
                // topology rather than by the MessageType property, which any sender can set to anything.
                var connectorType = typeof(IClientConnector<>).MakeGenericType(topic.MessageType);
                processor.ProcessMessageAsync += args =>
                    HandleAsync(args, subscription.Name, subscription.ConsumerType, connectorType);
                processor.ProcessErrorAsync += args => OnErrorAsync(args, fault);
                processors.Add(processor);
                await processor.StartProcessingAsync(cancellationToken);
            }

            // Only this instance's session, so a response can never be received by another instance.
            replyProcessor = connection.Client.CreateSessionProcessor(configuration.ReplyQueueName,
                new ServiceBusSessionProcessorOptions
                {
                    AutoCompleteMessages = false,
                    SessionIds = { ReplySessionId },
                    MaxConcurrentSessions = 1,
                    MaxConcurrentCallsPerSession = configuration.MaxConcurrentCalls,
                    MaxAutoLockRenewalDuration = configuration.MaxAutoLockRenewalDuration
                });
            replyProcessor.ProcessMessageAsync += HandleReplyAsync;
            replyProcessor.ProcessErrorAsync += args => OnErrorAsync(args, fault);
            await replyProcessor.StartProcessingAsync(cancellationToken);

            // Run until StopAsync/host shutdown cancels the token — same contract as RabbitMqClient.StartAsync — or
            // until unrecoverable errors fault the connector.
            _ready.Set();
            var cancelled = Task.Delay(Timeout.Infinite, cancellationToken);
            if (await Task.WhenAny(cancelled, fault.Task) == fault.Task)
                ExceptionDispatchInfo.Capture(await fault.Task).Throw();
            await cancelled;
        }
        finally
        {
            // Stopped here, not in StopAsync: the supervisor restarts by calling StartAsync again, and processors
            // left over from this run would otherwise keep consuming alongside the new ones.
            foreach (var processor in processors) await StopAsync(processor);
            if (replyProcessor is not null) await StopAsync(replyProcessor);
        }
    }

    public Task ReadyAsync(CancellationToken cancellationToken = default) => _ready.WaitAsync(cancellationToken);

    private async Task StopAsync(ServiceBusProcessor processor)
    {
        try
        {
            await processor.StopProcessingAsync(CancellationToken.None);
            await processor.DisposeAsync();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to stop a Service Bus processor cleanly");
        }
    }

    private async Task StopAsync(ServiceBusSessionProcessor processor)
    {
        try
        {
            await processor.StopProcessingAsync(CancellationToken.None);
            await processor.DisposeAsync();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to stop the Service Bus reply processor cleanly");
        }
    }

    // The SDK retries transient failures itself, so those are only logged. What can't heal without a restart — the
    // entity was deleted or disabled, access was revoked — is counted, and enough of them in a row fault the
    // connector so the supervisor restarts it and re-provisions the topology.
    private Task OnErrorAsync(ProcessErrorEventArgs args, TaskCompletionSource<Exception> fault)
    {
        var fatal = args.Exception is ServiceBusException
        {
            Reason: ServiceBusFailureReason.MessagingEntityNotFound or ServiceBusFailureReason.MessagingEntityDisabled
        } or UnauthorizedAccessException;

        if (ServiceBusFailures.IsBrokerUnavailable(args.Exception)) _monitor?.ReportDisconnected(args.Exception);

        if (!fatal)
        {
            _logger?.LogWarning(args.Exception, "Service Bus processor error ({Source}) on {Entity}",
                args.ErrorSource, args.EntityPath);
            return Task.CompletedTask;
        }

        if (Interlocked.Increment(ref _fatalErrors) >= ServiceBusConstants.FatalErrorThreshold)
        {
            _logger?.LogError(args.Exception,
                "Service Bus {Entity} failed {Count} times in a row; faulting the connector", args.EntityPath,
                _fatalErrors);
            fault.TrySetResult(args.Exception);
        }
        else
        {
            _logger?.LogWarning(args.Exception, "Service Bus processor error ({Source}) on {Entity}", args.ErrorSource,
                args.EntityPath);
        }

        return Task.CompletedTask;
    }

    private AbstractServiceBusConnector ResolveResponseConnector(ServiceBusReceivedMessage message)
    {
        if (!message.ApplicationProperties.TryGetValue(ServiceBusConstants.MessageTypeProperty, out var value) ||
            value?.ToString() is not { Length: > 0 } messageTypeName)
            return null;

        // Only a Result<TResponse> some request in this process is waiting on — never Type.GetType.
        var resultType = _responseSetter.ResolveResultType(messageTypeName);
        var connectorType = resultType is null ? null : typeof(IClientConnector<>).MakeGenericType(resultType);
        return connectorType is null
            ? null
            : (AbstractServiceBusConnector)serviceProvider.GetRequiredService(connectorType);
    }

    private async Task HandleAsync(ProcessMessageEventArgs args, string subscription, Type consumerType,
        Type connectorType)
    {
        if (serviceProvider.GetService(connectorType) is not AbstractServiceBusConnector connector)
        {
            // Nothing here can process it, and redelivering won't change that — park it, with the reason, instead
            // of dropping it silently.
            await args.DeadLetterMessageAsync(args.Message, "UnknownMessageType",
                "No consumer connector is registered for this subscription's message type.", CancellationToken.None);
            return;
        }

        var scope = new DeliveryScope(subscription, args);
        DeliveryScope.Current = scope;
        try
        {
            await connector.ProcessMessageReceivedAsync(args.Message.Body.ToString(), consumerType,
                args.Message.ReplyTo, args.Message.ReplyToSessionId, args.CancellationToken);

            // A dead-lettered delivery is already settled.
            if (!scope.DeadLettered)
                // CancellationToken.None deliberately: a message that was already handled must still be completed
                // even if the host is shutting down, or it's redelivered on restart.
                await args.CompleteMessageAsync(args.Message, CancellationToken.None);
            Interlocked.Exchange(ref _fatalErrors, 0);
            _monitor?.ReportConnected();
        }
        catch (Exception ex)
        {
            // RetryPipelineBehavior already owns retry/dead-letter handling and never rethrows in the normal case —
            // reaching here means that mechanism itself failed. Abandon rather than complete: the delivery count
            // bounds the redelivery, and the message ends up in the dead-letter queue with a reason.
            _logger?.LogCritical(ex, "Unhandled exception escaped the consumer pipeline for message {MessageId}",
                args.Message.MessageId);
            await AbandonAsync(args, ex);
        }
        finally
        {
            DeliveryScope.Current = null;
        }
    }

    // Gives the delivery back so that it is delivered again (and dead-lettered by the broker after MaxDeliveryCount),
    // with what went wrong as properties, which is what whoever finds it in the dead-letter queue looks at first.
    // A delivery whose lock is gone is not abandoned: the broker has already made it available again, and abandoning
    // would only fail.
    private async Task AbandonAsync(ProcessMessageEventArgs args, Exception exception)
    {
        if (ServiceBusFailures.IsLockLost(exception) || args.Message.LockedUntil <= DateTimeOffset.UtcNow)
        {
            _logger?.LogWarning(
                "The lock of message {MessageId} is gone, so it is not abandoned; the broker delivers it again",
                args.Message.MessageId);
            return;
        }

        try
        {
            await args.AbandonMessageAsync(args.Message, ServiceBusFailures.FaultProperties(exception),
                CancellationToken.None);
        }
        catch (Exception abandonEx)
        {
            _logger?.LogWarning(abandonEx, "Failed to abandon message {MessageId}", args.Message.MessageId);
        }
    }

    // Every message on this instance's session is a response to one of its own outstanding requests.
    private async Task HandleReplyAsync(ProcessSessionMessageEventArgs args)
    {
        try
        {
            if (ResolveResponseConnector(args.Message) is { } connector)
                await connector.ProcessResponseMessageAsync(args.Message.Body.ToString(), args.CancellationToken);
        }
        catch (Exception ex)
        {
            // Whoever was waiting on this response has its own timeout (Requester<TRequest>'s CancelAfter), so there's
            // nothing useful to retry — make it visible and move on.
            _logger?.LogCritical(ex, "Unhandled exception processing a response message");
        }
        finally
        {
            await args.CompleteMessageAsync(args.Message, CancellationToken.None);
        }
    }

    public string GetTopicName(Type messageType, string destination = null) =>
        _topicNamesByMessageType.GetOrAdd((messageType, destination),
            key => topologyBuilder.ResolveTopicName(key.MessageType, key.Destination));

    public async Task PublishAsync(string topic, string messageBody, string messageTypeName,
        OutgoingOptions options = default, CancellationToken token = default)
    {
        var message = new ServiceBusMessage(messageBody) { ContentType = "application/json" };
        CopyHeaders(message, options.Headers, messageTypeName);
        if (options.CorrelationId is { } correlationId) message.CorrelationId = correlationId.ToString("D");
        if (options.MessageId is { } id) message.MessageId = id.ToString();
        if (options.IsRequest)
        {
            message.ReplyTo = ReplyQueueName;
            message.ReplyToSessionId = ReplySessionId;
        }

        if (options.ScheduledEnqueueTime is { } at) message.ScheduledEnqueueTime = at;
        if (options.TargetSubscription is { Length: > 0 } target)
            message.ApplicationProperties[ServiceBusConstants.TargetProperty] = target;

        await _monitor.RunAsync(() => GetSender(topic).SendMessageAsync(message, token),
            ServiceBusFailures.IsBrokerUnavailable);
    }

    // What FxLink itself reads goes last, so that an exposed header can't replace it. The message type is read back on
    // receive to resolve which IClientConnector<TMessage> to dispatch into.
    private static void CopyHeaders(ServiceBusMessage message, IReadOnlyDictionary<string, string> headers,
        string messageTypeName)
    {
        if (headers is not null)
            foreach (var (name, value) in headers)
                message.ApplicationProperties[name] = value;
        message.ApplicationProperties[ServiceBusConstants.MessageTypeProperty] = messageTypeName;
    }

    public async Task PublishReplyAsync(string replyQueue, string sessionId, string messageBody,
        string messageTypeName, IReadOnlyDictionary<string, string> headers = null, CancellationToken token = default)
    {
        var message = new ServiceBusMessage(messageBody) { ContentType = "application/json", SessionId = sessionId };
        CopyHeaders(message, headers, messageTypeName);
        await _monitor.RunAsync(() => GetSender(replyQueue).SendMessageAsync(message, token),
            ServiceBusFailures.IsBrokerUnavailable);
    }

    public Task<bool> HasSubscriptionsAsync(string topic, CancellationToken token = default) =>
        _monitor.RunAsync(async () =>
        {
            await foreach (var _ in connection.Administration.GetSubscriptionsAsync(topic, token)) return true;
            return false;
        }, ServiceBusFailures.IsBrokerUnavailable);

    public async ValueTask EnsureTopicAsync(string topic, CancellationToken token = default)
    {
        if (!configuration.AutoProvision || _knownTopics.ContainsKey(topic)) return;
        await _monitor.RunAsync(() => provisioner.EnsureTopicAsync(topic, token), ServiceBusFailures.IsBrokerUnavailable);
        _knownTopics.TryAdd(topic, true);
    }

    private ServiceBusSender GetSender(string entity) =>
        _senders.GetOrAdd(entity, connection.Client.CreateSender);

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        // Nothing to tear down: processors stop with the token StartAsync was given, the connection is owned (and
        // disposed) by IServiceBusConnectionProvider, and the topics and subscriptions are meant to outlive this
        // instance — other instances of the same consumer type keep reading through them.
        return Task.CompletedTask;
    }
}