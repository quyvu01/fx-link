using System.Collections.Concurrent;
using FxLink.Configurators;
using System.Text;
using System.Threading.Channels;
using FxLink.Abstractions;
using FxLink.Implementations;
using FxLink.Registries;
using FxLink.Statics;
using FxLink.RabbitMq.Abstractions;
using FxLink.RabbitMq.Entities;
using FxLink.RabbitMq.Exceptions;
using FxLink.RabbitMq.Extensions;
using FxLink.RabbitMq.Registries;
using FxLink.Wrappers;
using FxLink.Supervision;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace FxLink.RabbitMq.Implementations;

internal class RabbitMqClient(IServiceProvider serviceProvider) : IRabbitMqClient, IMessageBrokerConnector
{
    private readonly IRabbitMqConfiguration _rabbitMqConfiguration =
        serviceProvider.GetRequiredService<IRabbitMqConfiguration>();

    private readonly ConcurrentDictionary<string, Type> _exchangeMapCollectorType = [];
    private readonly IMessageKeys _messageKeys = serviceProvider.GetRequiredService<IMessageKeys>();
    private readonly ILogger<RabbitMqClient> _logger = serviceProvider.GetRequiredService<ILogger<RabbitMqClient>>();

    private readonly MessageTypeResolver _messageTypeResolver =
        serviceProvider.GetRequiredService<MessageTypeResolver>();

    private readonly IInMemoryResponseSetter _responseSetter =
        serviceProvider.GetRequiredService<IInMemoryResponseSetter>();

    private readonly ReadySignal _ready = new();

    // Told when the connection drops and when it is back, so the outbox waits for the broker instead of counting
    // failed sends against its messages. Null when the host registered none.
    private readonly IBrokerConnectionMonitor _monitor = serviceProvider.GetService<IBrokerConnectionMonitor>();

    private IConnection _connection;

    // Exchanges this process has made sure exist, so each is declared once and not on every publish.
    private readonly ConcurrentDictionary<string, bool> _publishExchanges = new();

    // What is declared only when something first needs it (a delayed publish, a retry, a dead letter), and so costs
    // nothing for an exchange that never sees one.
    private readonly ConcurrentDictionary<string, OnceAsync> _topologyOnce = new();

    // Per exchange of retries or of dead letters, what each consumer of this process declares for it, by queue.
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, OnceAsync>> _deliveryTopology = new();

    private Channel<IChannel> _channelPool;

    // The connection being closed explains any failure of a call that needs it, whatever exception it surfaced as.
    private bool IsBrokerUnavailable(Exception exception) =>
        RabbitMqFailures.IsBrokerUnavailable(exception) || _connection is { IsOpen: false };

    public Task PublishMessageAsync(MessagePublisher message, CancellationToken token = default) =>
        _monitor.RunAsync(() => PublishCoreAsync(message, token), IsBrokerUnavailable);

    private async Task PublishCoreAsync(MessagePublisher message, CancellationToken token)
    {
        var channel = await _channelPool.Reader.ReadAsync(token);
        try
        {
            // A channel that closed while idle (the connection was cut) is replaced here; if the broker is still
            // down this throws, and the finally below puts the dead channel back so the pool keeps its slot.
            if (!channel.IsOpen) channel = await CreatePublishChannelAsync(token);
            // Responses go through the default exchange to the exclusive, non-durable reply queue —
            // persisting them would only cost disk writes for messages that cannot outlive the queue.
            if (_rabbitMqConfiguration.Durable && message.ExchangeName.Length > 0)
                message.Props.DeliveryMode = DeliveryModes.Persistent;

            // With PublisherConfirms on, this only returns once the broker has acked the message (and
            // throws PublishException if it nacked it), not merely once it's written to the socket.
            await channel.BasicPublishAsync(message.ExchangeName, message.RoutingKey, mandatory: message.Mandatory,
                basicProperties: message.Props, message.MessageBody, token);
        }
        catch (PublishException ex) when (ex.IsReturn)
        {
            // Mandatory publishes are returned when no queue is bound yet (e.g. nobody consumes this message
            // type) — the same outcome as without confirms, where BasicReturnAsync only logs it. Not a
            // failure of the publish itself, so don't turn it into one.
            _logger.LogWarning("Message returned as unroutable. Exchange={Exchange} RoutingKey={RoutingKey}",
                message.ExchangeName, message.RoutingKey);
        }
        finally
        {
            if (channel.IsOpen)
            {
                await _channelPool.Writer.WriteAsync(channel, token);
            }
            else
            {
                _publishExchanges.TryRemove(message.ExchangeName, out _); // it may be gone: declare it again
                _logger.LogWarning(
                    "Publish channel was closed by the broker while publishing to exchange {ExchangeName}; replacing it in the pool",
                    message.ExchangeName);
                IChannel replacement;
                try
                {
                    replacement = await CreatePublishChannelAsync(token);
                }
                catch
                {
                    // Still no connection: keep the slot with the dead channel, so the pool does not shrink on every
                    // failed publish and run dry. The next publish replaces it.
                    replacement = channel;
                }

                await _channelPool.Writer.WriteAsync(replacement, token);
            }
        }
    }

    // Publishing a message nobody consumes yet must not fail with NOT_FOUND (which also
    // closes the channel), so the publisher declares the exchange itself.
    public Task EnsureExchangeAsync(string exchangeName, CancellationToken token = default) =>
        _monitor.RunAsync(() => EnsureExchangeCoreAsync(exchangeName, token), IsBrokerUnavailable);

    private async Task EnsureExchangeCoreAsync(string exchangeName, CancellationToken token)
    {
        if (_publishExchanges.ContainsKey(exchangeName)) return;
        try
        {
            await DeclareExchangeCoreAsync(exchangeName, token);
        }
        catch (OperationInterruptedException ex) when (ex.ShutdownReason?.ReplyCode is 403 or 406)
        {
            // Externally managed: it exists with other settings, or this user may not configure it.
            _logger.LogDebug(ex, "Exchange {Exchange} was not declared by the publisher", exchangeName);
        }

        _publishExchanges.TryAdd(exchangeName, true);
    }

    public Task DeclareExchangeAsync(string exchangeName, CancellationToken token = default) =>
        _monitor.RunAsync(() => DeclareExchangeCoreAsync(exchangeName, token), IsBrokerUnavailable);

    private async Task DeclareExchangeCoreAsync(string exchangeName, CancellationToken token)
    {
        // Short-lived scratch channel, same reasoning as the consumer-side declares in StartAsync:
        // a declare failure here must not risk taking down a pooled publish channel.
        await using var channel = await _connection.CreateChannelAsync(cancellationToken: token);
        await channel.ExchangeDeclareAsync(exchangeName, ExchangeType.Fanout,
            durable: _rabbitMqConfiguration.Durable, cancellationToken: token);
    }

    public Task EnsureTopologyAsync(string key, Func<IChannel, CancellationToken, Task> declare,
        CancellationToken token = default) =>
        _monitor.RunAsync(() => _topologyOnce.GetOrAdd(key, _ => OnceOf(declare)).EnsureAsync(token),
            IsBrokerUnavailable);

    public Task EnsureDeliveryTopologyAsync(string exchangeName, CancellationToken token = default) =>
        _monitor.RunAsync(async () =>
        {
            if (_deliveryTopology.TryGetValue(exchangeName, out var declarations) && !declarations.IsEmpty)
                foreach (var declaration in declarations.Values)
                    await declaration.EnsureAsync(token);
            else
                // Nothing in this process consumes from it: publish to an exchange that exists, as a plain publish does.
                await EnsureExchangeCoreAsync(exchangeName, token);
        }, IsBrokerUnavailable);

    // What a consumer declares for an exchange of retries or of dead letters, kept until the first message for it.
    // Registered again (and so forgotten as done) whenever the consumer sets itself up again.
    private void ExpectDeliveryTopology(string exchangeName, string queueName,
        Func<IChannel, CancellationToken, Task> declare) =>
        _deliveryTopology.GetOrAdd(exchangeName, _ => new ConcurrentDictionary<string, OnceAsync>())[queueName] =
            OnceOf(declare);

    // A scratch channel, for the reason DeclareExchangeCoreAsync gives.
    private OnceAsync OnceOf(Func<IChannel, CancellationToken, Task> declare) => new(async token =>
    {
        await using var channel = await _connection.CreateChannelAsync(cancellationToken: token);
        await declare(channel, token);
    });

    // A broker that restarted may have lost what was declared; declare it again on the next need.
    private void ForgetDeclaredTopology()
    {
        _topologyOnce.Clear();
        foreach (var declarations in _deliveryTopology.Values)
        foreach (var declaration in declarations.Values)
            declaration.Reset();
    }

    private async Task<IChannel> CreatePublishChannelAsync(CancellationToken cancellationToken = default)
    {
        var confirms = _rabbitMqConfiguration.PublisherConfirms;
        var channel = await _connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: confirms,
                publisherConfirmationTrackingEnabled: confirms), cancellationToken);
        // With confirm tracking, a returned message already surfaces as PublishException.IsReturn in
        // PublishMessageAsync, which logs it there.
        if (confirms) return channel;

        channel.BasicReturnAsync += (_, ea) =>
        {
            _logger.LogWarning(
                "Message returned as unroutable. Exchange={Exchange} RoutingKey={RoutingKey} ReplyCode={ReplyCode} ReplyText={ReplyText}",
                ea.Exchange, ea.RoutingKey, ea.ReplyCode, ea.ReplyText);
            return Task.CompletedTask;
        };
        return channel;
    }

    public string ReplyQueueName { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken = default) =>
        _monitor.ObserveStartAsync(() => StartCoreAsync(cancellationToken), RabbitMqFailures.IsBrokerUnavailable, cancellationToken);

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        _ready.Reset();
        _publishExchanges.Clear();
        ForgetDeclaredTopology();
        var userName = _rabbitMqConfiguration.RabbitMqUserName;
        var password = _rabbitMqConfiguration.RabbitMqPassword;
        var connectionFactory = new ConnectionFactory
        {
            HostName = _rabbitMqConfiguration.RabbitMqHost,
            VirtualHost = _rabbitMqConfiguration.RabbitMqVirtualHost,
            Port = _rabbitMqConfiguration.RabbitMqPort,
            Ssl = _rabbitMqConfiguration.SslOption ?? new SslOption(),
            UserName = userName,
            Password = password,
            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(10)
        };
        _rabbitMqConfiguration.ConfigureConnection?.Invoke(connectionFactory);

        _connection = await connectionFactory.CreateConnectionAsync(cancellationToken);

        // AutomaticRecoveryEnabled reconnects transparently and retries indefinitely on its own —
        // an ordinary connection drop is not a failure the supervisor needs to know about. These
        // handlers are purely observational; StartAsync must keep running through them (see the
        // Task.Delay wait at the bottom of this method).
        _connection.ConnectionShutdownAsync += (_, args) =>
        {
            // Closing the connection on purpose (StopAsync) is no outage.
            if (args.Initiator != ShutdownInitiator.Application)
                _monitor?.ReportDisconnected(args.Exception ??
                                             new BrokerUnreachableException(new IOException(args.ReplyText)));
            _logger.LogWarning("RabbitMQ connection shut down (ReplyText={ReplyText}); " +
                               "AutomaticRecoveryEnabled will attempt to reconnect.", args.ReplyText);
            return Task.CompletedTask;
        };
        _connection.RecoverySucceededAsync += (_, _) =>
        {
            _monitor?.ReportConnected();
            _publishExchanges.Clear(); // non-durable exchanges do not survive a broker restart
            ForgetDeclaredTopology();
            _logger.LogInformation("RabbitMQ connection recovered successfully.");
            return Task.CompletedTask;
        };
        _connection.ConnectionRecoveryErrorAsync += (_, args) =>
        {
            _logger.LogWarning(args.Exception, "RabbitMQ connection recovery attempt failed; will retry.");
            return Task.CompletedTask;
        };

        // ReplyQueueName is server-named (declared with an empty name). On automatic connection
        // recovery, RabbitMQ.Client redeclares it and the broker assigns a brand-new name — the
        // old one is gone. Without this handler, ReplyQueueName would stay stuck on the old,
        // now-nonexistent name forever, and every response publish would NO_ROUTE from that point
        // on, since no queue by that name exists anymore.
        _connection.QueueNameChangedAfterRecoveryAsync += (_, args) =>
        {
            if (args.NameBefore != ReplyQueueName) return Task.CompletedTask;
            _logger.LogInformation(
                "Reply queue name changed after connection recovery: {OldName} -> {NewName}",
                args.NameBefore, args.NameAfter);
            ReplyQueueName = args.NameAfter;
            return Task.CompletedTask;
        };

        await ChannelsInitializeAsync();

        // Recyclable: AutomaticRecoveryEnabled only recovers when the *connection* drops. A channel
        // can also be closed on its own (broker-side protocol error, ...) while the connection stays
        // up, and nothing would ever reopen it. Recycle<T> makes that self-healing instead — every
        // time the reply channel is needed, GetChannelAsync() transparently hands back a live one,
        // re-running the queue-declare + consumer setup if the previous one died.
        var replyChannelRecycle = new Recycle<RecyclableChannel>(() => new RecyclableChannel(_connection,
            async channel =>
            {
                var replyQueue = await channel.QueueDeclareAsync(durable: false, exclusive: true,
                    autoDelete: false, arguments: null, cancellationToken: cancellationToken);
                ReplyQueueName = replyQueue.QueueName;
                var replyConsumer = new AsyncEventingBasicConsumer(channel);
                replyConsumer.ReceivedAsync += async (sender, ea) =>
                {
                    var ackChannel = ((AsyncEventingBasicConsumer)sender).Channel;
                    var messageType = GetMessageTypeName(ea.BasicProperties);
                    // Only a Result<TResponse> some request in this process is waiting on — never Type.GetType.
                    var connector = ResolveConnector(_responseSetter.ResolveResultType(messageType) is { } resultType
                        ? typeof(IClientConnector<>).MakeGenericType(resultType)
                        : null);
                    if (connector is null)
                    {
                        await AckUnroutableAsync(ackChannel, ea, messageType);
                        return;
                    }

                    try
                    {
                        await connector.ProcessResponseMessageAsync(ea);
                    }
                    catch (Exception ex)
                    {
                        // RetryPipelineBehavior already owns retry/dead-letter handling and never
                        // rethrows in the normal case — reaching here means that mechanism itself
                        // failed (e.g. IPublisher missing, publish channel down). Ack anyway to
                        // avoid an uncontrolled redelivery loop; the failure is only visible via
                        // this log.
                        _logger.LogCritical(ex,
                            "Unhandled exception escaped the consumer pipeline for {MessageType}",
                            messageType);
                    }

                    await ackChannel.BasicAckAsync(ea.DeliveryTag, false, ea.CancellationToken);
                };
                await channel.BasicConsumeAsync(ReplyQueueName, false, replyConsumer,
                    cancellationToken: cancellationToken);
            }, null, cancellationToken));

        await replyChannelRecycle.Current.GetChannelAsync();
        _ = MonitorRecycleAsync(replyChannelRecycle, cancellationToken);

        var messageKeys = _messageKeys.GetMessageKeys();

        // Fail fast if two locally-consumed message types resolve to the same exchange name —
        // RabbitMQ would fan out both types' messages to every queue bound to that exchange, so
        // this must be caught here, before any channel/consumer is set up, not left to silently
        // misroute at runtime (see _exchangeMapCollectorType below).
        var duplicateExchangeGroup = messageKeys.Keys
            .GroupBy(GetExchangeName)
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicateExchangeGroup is not null)
            throw new RabbitMqException.DuplicateExchangeName(duplicateExchangeGroup.Key, [.. duplicateExchangeGroup]);

        var tasks = messageKeys
            .Select(x => x.Value.Select(k => new
            {
                ConsumerType = k, MessageType = x.Key
            }))
            .SelectMany(a => a)
            .GroupBy(a => a.ConsumerType)
            .Select(async c =>
            {
                var consumerType = c.Key;
                var messageTypes = c.Select(g => g.MessageType).ToArray();
                var consumerConfiguration = (serviceProvider
                        .GetRequiredService(typeof(IConsumerConfiguratorResolver<>).MakeGenericType(consumerType)) as
                    IConsumerConfiguratorResolver)!;

                var receiveEndpointDefinition = consumerConfiguration.Resolve<IConsumerEndpointConfigurator>();

                var (queueName, deleteOnIdle) = receiveEndpointDefinition switch
                {
                    { } val => new QueueConfiguration(EndpointName.Of(val.Endpoint), EndpointName.IdleTimeoutOf(val)),
                    _ => new QueueConfiguration(consumerType.GetConsumerName(), null)
                };

                // A queue per instance for messages that name an instance. It is temporary:
                // the next start has a new id, so nothing could ever read this one again.
                var perInstance = typeof(IInstanceConsumer).IsAssignableFrom(consumerType);
                if (perInstance)
                {
                    var instanceId = serviceProvider.GetRequiredService<ServiceInstanceIdentity>().Id;
                    (queueName, deleteOnIdle) = ($"{queueName}.{instanceId:N}", IInstanceConsumer.EndpointIdleTimeout);
                }

                var durable = _rabbitMqConfiguration.Durable && !perInstance;
                var deadLetterQueue = queueName.DeadLetterQueueName();
                // A temporary endpoint (deleted when idle, and not durable) belongs to this instance alone.
                // RabbitMQ 4 no longer allows a transient queue that is not exclusive.
                var exclusive = deleteOnIdle is not null && !durable;
                // x-expires: the broker deletes a queue nobody has consumed from for that long. The queue is
                // declared with it, so changing the time of a queue that already exists needs the queue deleted first.
                var queueArguments = ExpiresArguments(deleteOnIdle);

                await DeclareTopologyAsync();

                var dispatchDefinition = consumerConfiguration.Resolve<IConsumerDispatchDefinition>()
                                         ?? ConsumerDispatchDefinition.FromConfiguration(_rabbitMqConfiguration);
                var prefetchCount = dispatchDefinition.PrefetchCount;
                var concurrentMessageLimit = dispatchDefinition.ConcurrentMessageLimit;
                var createChannelOptions = new CreateChannelOptions(
                    publisherConfirmationsEnabled: false,
                    publisherConfirmationTrackingEnabled: false,
                    consumerDispatchConcurrency: concurrentMessageLimit);

                // Recyclable, same reasoning as the reply channel above: AutomaticRecoveryEnabled only
                // covers connection drops, not this specific channel getting closed on its own. Every
                // time it's (re)created, re-verify topology and resubscribe from scratch.
                var consumerChannelRecycle = new Recycle<RecyclableChannel>(() => new RecyclableChannel(_connection,
                    async channel =>
                    {
                        await DeclareTopologyAsync();

                        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: prefetchCount,
                            global: false, cancellationToken);

                        var consumer = new AsyncEventingBasicConsumer(channel);
                        consumer.ReceivedAsync += async (sender, ea) =>
                        {
                            var ackChannel = ((AsyncEventingBasicConsumer)sender).Channel;

                            // We will try to resolve exchange to check if we have the message or not...
                            var connectorType = _exchangeMapCollectorType.GetValueOrDefault(ea.Exchange);
                            if (connectorType is null &&
                                _messageTypeResolver.Resolve(GetMessageTypeName(ea.BasicProperties)) is
                                    { } messageType)
                                connectorType = typeof(IClientConnector<>).MakeGenericType(messageType);

                            // Every path below must ack or nack: an early return would leave the delivery
                            // unacked for the channel's whole lifetime, permanently holding one prefetch
                            // slot — enough of them and the consumer stops receiving anything.
                            var connector = ResolveConnector(connectorType);
                            if (connector is null)
                            {
                                await AckUnroutableAsync(ackChannel, ea, GetMessageTypeName(ea.BasicProperties));
                                return;
                            }

                            try
                            {
                                await connector.ProcessMessageReceivedAsync(ea, consumerType);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogCritical(ex,
                                    "Unhandled exception escaped the consumer pipeline for {MessageType}",
                                    connectorType);

                                if (_rabbitMqConfiguration.RequeueOnFailureDelay is { } requeueDelay)
                                {
                                    await RequeueAfterDelayAsync(ackChannel, ea, requeueDelay);
                                    return;
                                }
                            }

                            await ackChannel.BasicAckAsync(ea.DeliveryTag, false, ea.CancellationToken);
                        };

                        await channel.BasicConsumeAsync(queueName, false, consumer,
                            cancellationToken: cancellationToken);
                    }, createChannelOptions, cancellationToken));

                await consumerChannelRecycle.Current.GetChannelAsync();
                _ = MonitorRecycleAsync(consumerChannelRecycle, cancellationToken);
                return;

                // Topology declare uses its own short-lived scratch channel (same reasoning as
                // DeclareExchangeAsync): a declare failure must not risk taking down the long-lived
                // consuming channel below. Idempotent, so it's safe to rerun every time the
                // consumer channel is (re)created — see the setup callback further down.
                async Task DeclareTopologyAsync()
                {
                    await using var declareChannel = await _connection
                        .CreateChannelAsync(cancellationToken: cancellationToken);

                    await declareChannel.QueueDeclareAsync(queue: queueName, durable: durable,
                        exclusive: exclusive, autoDelete: false, arguments: queueArguments,
                        cancellationToken: cancellationToken);

                    foreach (var messageType in messageTypes)
                    {
                        // A consumer with a destination (a Uri-addressed activity) listens on the exchange of that destination only; the shared one would
                        // hand it everything addressed elsewhere.
                        var destinationName = ConsumerDestinations.Of(serviceProvider, consumerType, messageType);
                        var exchangeName = GetExchangeName(messageType).WithDestination(destinationName);

                        var connectorType = typeof(IClientConnector<>).MakeGenericType(messageType);
                        _exchangeMapCollectorType.TryAdd(exchangeName, connectorType);
                        // Delayed deliveries arrive via the delay exchange, which hands them to the exchange above.
                        _exchangeMapCollectorType.TryAdd(exchangeName.GetDelayExchangeName(), connectorType);
                        await declareChannel.ExchangeDeclareAsync(exchangeName, type: ExchangeType.Fanout,
                            durable: _rabbitMqConfiguration.Durable, cancellationToken: cancellationToken);
                        await declareChannel.QueueBindAsync(queue: queueName, exchangeName, string.Empty,
                            cancellationToken: cancellationToken);

                        // Only the queue and the exchange of the message are made here. What a retry and a dead letter
                        // need is declared when the first one is published, so a message that is never retried or
                        // dead-lettered costs the broker nothing for them.
                        var retryExchange = exchangeName.GetRetryExchangeName();
                        var retryQueue = queueName.RetryConsumerName(messageType, destinationName);
                        ExpectDeliveryTopology(retryExchange, retryQueue, async (channel, token) =>
                        {
                            await channel.ExchangeDeclareAsync(retryExchange, ExchangeType.Fanout,
                                durable: _rabbitMqConfiguration.Durable, cancellationToken: token);
                            await channel.QueueDeclareAsync(retryQueue, durable: durable,
                                exclusive: exclusive, autoDelete: false,
                                arguments: new Dictionary<string, object>(queueArguments ?? [])
                                {
                                    ["x-dead-letter-exchange"] = exchangeName,
                                    ["x-dead-letter-routing-key"] = string.Empty
                                }, cancellationToken: token);
                            await channel.QueueBindAsync(retryQueue, retryExchange, string.Empty,
                                cancellationToken: token);
                        });

                        var deadLetterExchange = exchangeName.GetDeadLetterExchangeName();
                        ExpectDeliveryTopology(deadLetterExchange, deadLetterQueue, async (channel, token) =>
                        {
                            await channel.ExchangeDeclareAsync(deadLetterExchange, ExchangeType.Fanout,
                                durable: _rabbitMqConfiguration.Durable, cancellationToken: token);
                            await channel.QueueDeclareAsync(queue: deadLetterQueue,
                                durable: durable, exclusive: exclusive, autoDelete: false,
                                arguments: queueArguments, cancellationToken: token);
                            await channel.QueueBindAsync(deadLetterQueue, deadLetterExchange, string.Empty,
                                cancellationToken: token);
                        });
                    }
                }
            });
        await Task.WhenAll(tasks);
        // Only now: the publish channels exist and every queue is bound, so nothing published is unroutable.
        _monitor?.ReportConnected();
        _ready.Set();
        // Run until StopAsync/host shutdown cancels this token. Deliberately not tied to
        // ConnectionShutdownAsync — see the handler registered above for why.
        await Task.Delay(Timeout.Infinite, cancellationToken);
    }

    public Task ReadyAsync(CancellationToken cancellationToken = default) => _ready.WaitAsync(cancellationToken);

    // Reply channel and consumer channels are consume-only: nothing calls GetChannelAsync() again on
    // its own once BasicConsumeAsync is set up, so nobody would ever notice (or act on) Stopping
    // firing. This loop is what turns any Recycle<RecyclableChannel> into an actual self-healing
    // consumer: wait for the current one to die, eagerly pull the replacement (which lazily
    // recreates + reruns topology-declare/consume setup), then go wait on whatever is current now.
    private static async Task MonitorRecycleAsync(Recycle<RecyclableChannel> recycle,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var dying = recycle.Current;
            await dying.Stopping;
            if (cancellationToken.IsCancellationRequested) return;

            // Recycle<T> swaps Current to a fresh, not-yet-created instance from its own
            // continuation on this same Stopping task — spin until that's visible here too
            // (single reference write racing another continuation, resolves in a tick or two).
            RecyclableChannel next;
            while (ReferenceEquals(next = recycle.Current, dying)) await Task.Yield();

            await next.GetChannelAsync();
        }
    }


    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_connection is not null) await _connection.CloseAsync(cancellationToken);
    }

    private async Task ChannelsInitializeAsync()
    {
        var poolSize = _rabbitMqConfiguration.PublishChannelPoolSize;
        var options = new BoundedChannelOptions(poolSize) { FullMode = BoundedChannelFullMode.Wait };
        _channelPool = Channel.CreateBounded<IChannel>(options);
        for (var i = 0; i < poolSize; i++)
        {
            var channel = await CreatePublishChannelAsync();
            await _channelPool.Writer.WriteAsync(channel);
        }
    }

    // GetService, not GetRequiredService: a Type header naming a message type this process doesn't
    // consume must not throw inside the delivery handler (which would leave the delivery unacked).
    // The x-message-type header has the full name. Type is no longer written (it is limited to 255 bytes); it is
    // only read as a fallback for deliveries from publishers that predate the header, or from other stacks.
    private static string GetMessageTypeName(IReadOnlyBasicProperties properties)
    {
        if (properties.Headers is { } headers &&
            headers.TryGetValue(MessagingConstants.Headers.MessageTypeKey, out var value))
        {
            // A string in a header table is read back as bytes.
            var name = value switch
            {
                string text => text,
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                ReadOnlyMemory<byte> memory => Encoding.UTF8.GetString(memory.Span),
                _ => null
            };
            if (name is { Length: > 0 }) return name;
        }

        return properties.Type;
    }

    private AbstractRabbitMqConnector ResolveConnector(Type connectorType) =>
        connectorType is null ? null : serviceProvider.GetService(connectorType) as AbstractRabbitMqConnector;

    // Nothing in this process can handle the delivery, and redelivering it would never change that.
    private async Task AckUnroutableAsync(IChannel channel, BasicDeliverEventArgs ea, string messageType)
    {
        _logger.LogWarning(
            "Dropping a delivery with no matching consumer. Exchange={Exchange} Type={MessageType}",
            ea.Exchange, messageType);
        await channel.BasicAckAsync(ea.DeliveryTag, false, ea.CancellationToken);
    }

    private async Task RequeueAfterDelayAsync(IChannel channel, BasicDeliverEventArgs ea, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, ea.CancellationToken);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, ea.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Channel/consumer is shutting down: the broker requeues every unacked delivery when the
            // channel closes, so there's nothing left to do here.
        }
    }

    private string GetExchangeName(Type messageType)
    {
        var messageDefinition = serviceProvider.GetService(typeof(IMessageDefinition<>).MakeGenericType(messageType));
        return messageDefinition is not IMessageDefinition definition
            ? messageType.GetExchangeName()
            : definition.MessageConfigurator.GetName();
    }

    private static Dictionary<string, object> ExpiresArguments(TimeSpan? deleteOnIdle) =>
        deleteOnIdle is { } idle
            ? new Dictionary<string, object> { ["x-expires"] = (long)Math.Max(1, idle.TotalMilliseconds) }
            : null;

    private sealed record QueueConfiguration(string QueueName, TimeSpan? DeleteOnIdleTime);
}