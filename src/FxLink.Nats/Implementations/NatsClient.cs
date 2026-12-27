using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Implementations;
using FxLink.Nats.Abstractions;
using FxLink.Nats.Constants;
using FxLink.Nats.Extensions;
using FxLink.Nats.Registries;
using FxLink.Registries;
using FxLink.Statics;
using FxLink.Supervision;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace FxLink.Nats.Implementations;

internal sealed class NatsClient(
    INatsConnectionProvider natsConnection,
    IMessageKeys messageKeys,
    IServiceProvider serviceProvider,
    INatsConfiguration natsConfiguration)
    : IMessageBrokerConnector, INatsMessagingClient
{
    private const string MessageTypeHeader = "MessageType";
    private const string ReplyToHeader = "ReplyTo";

    private readonly ILogger<NatsClient> _logger = serviceProvider.GetService<ILogger<NatsClient>>();

    private readonly MessageTypeResolver _messageTypeResolver =
        serviceProvider.GetRequiredService<MessageTypeResolver>();

    private readonly IInMemoryResponseSetter _responseSetter =
        serviceProvider.GetRequiredService<IInMemoryResponseSetter>();

    private readonly ReadySignal _ready = new();

    // The client reconnects by itself and tells the monitor when it has lost the server and when it is back, so the
    // outbox waits instead of counting failed sends. Null when the host registered none.
    private readonly IBrokerConnectionMonitor _monitor = serviceProvider.GetService<IBrokerConnectionMonitor>();

    // A send while the connection is down would wait for the client to reconnect and so never fail; failing at once
    // lets the caller keep the message and try later.
    private Task SendAsync(Func<Task> send) => _monitor.RunAsync(async () =>
    {
        if (natsConnection.Connection.ConnectionState != NatsConnectionState.Open)
            throw new NatsConnectionFailedException("The NATS connection is not open");
        await send();
    }, NatsFailures.IsBrokerUnavailable);

    // This instance's own consumers (see IInstanceConsumer), removed in StopAsync.
    private readonly ConcurrentDictionary<string, bool> _instanceConsumers = new();

    // subject -> the message type published on it. Consumed messages are resolved by the subject they
    // were delivered on first — it's fixed by the topology, not by whoever published — and only fall
    // back to the (untrusted) MessageType header through the MessageTypeResolver allow-list.
    private readonly ConcurrentDictionary<string, Type> _messageTypesBySubject = new();

    // One subject per message type inside the single shared stream (the fan-out point, mirrors
    // RabbitMq's fanout exchange); one durable pull consumer per consumer type reads the subjects
    // it consumes.
    private readonly ConcurrentDictionary<Type, string> _messageNamesByType = new();

    // What a consumer of this process reads dead letters with, by the subject they are parked on. The durable consumer
    // behind it is made when the first dead letter is published (see EnsureDeadLetterConsumerAsync), not when the
    // consumer starts.
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, DeadLetterConsumer>>
        _deadLetterConsumers = new();

    private readonly record struct DeadLetterConsumer(string[] Subjects, TimeSpan DeleteOnIdle);

    private bool _supportsScheduling;
    private bool _connectionEventsHooked;

    // Unique per process instance and never shared: only this instance's requests point at it.
    public string ReplySubject { get; } = $"_INBOX.fxlink.{Guid.NewGuid():N}";

    public Task StartAsync(CancellationToken cancellationToken = default) =>
        _monitor.ObserveStartAsync(() => StartCoreAsync(cancellationToken), NatsFailures.IsBrokerUnavailable, cancellationToken);

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        _ready.Reset();
        await natsConnection.Connection.ConnectAsync();
        EnsureJetStreamAvailable();
        DetectServerCapabilities();
        HookConnectionEvents();

        var messageKeyMap = messageKeys.GetMessageKeys(); // messageType -> consumerTypes[]
        foreach (var messageType in messageKeyMap.Keys)
            _messageTypesBySubject.TryAdd(GetSubject(messageType), messageType);

        if (natsConfiguration.AutoProvision) await ProvisionStreamAsync(cancellationToken);

        // Invert messageType -> consumerTypes[] into consumerType -> messageTypes it consumes, so
        // each consumer only filters on the subjects it actually needs.
        var messageTypesByConsumerType = messageKeyMap
            .SelectMany(kv => kv.Value.Select(consumerType => (consumerType, messageType: kv.Key)))
            .GroupBy(x => x.consumerType, x => x.messageType);

        // Loops started here must die with this StartAsync call, not just with the host: the
        // supervisor re-invokes StartAsync to restart a faulted connector, and loops left over from
        // the previous run would otherwise keep consuming alongside the new ones.
        using var loopsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var fault = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loops = new List<Task>();

        try
        {
            foreach (var group in messageTypesByConsumerType)
            {
                var consumerType = group.Key;
                var endpoint = ResolveEndpoint(consumerType);
                var consumerName = ResolveConsumerName(consumerType, endpoint);
                var deleteOnIdle = EndpointName.IdleTimeoutOf(endpoint) ?? default;
                var messageTypes = group.ToArray();
                foreach (var messageType in messageTypes)
                    if (SubjectOf(consumerType, messageType, false) is { } subject)
                        _messageTypesBySubject.TryAdd(subject, messageType);

                if (natsConfiguration.AutoProvision && typeof(IInstanceConsumer).IsAssignableFrom(consumerType))
                {
                    // A consumer per instance, so each one gets its own copy of the messages. No dead-letter
                    // consumer: nobody would read it once the instance is gone.
                    var instanceId = serviceProvider.GetRequiredService<ServiceInstanceIdentity>().Id;
                    consumerName = $"{consumerName}-{instanceId:N}";
                    await ProvisionConsumerAsync(consumerName, SubjectsOf(consumerType, messageTypes, false),
                        cancellationToken, deleteOnIdle == default ? IInstanceConsumer.EndpointIdleTimeout : deleteOnIdle);
                    _instanceConsumers.TryAdd(consumerName, true);
                }
                else if (natsConfiguration.AutoProvision)
                {
                    await ProvisionConsumerAsync(consumerName,
                        SubjectsOf(consumerType, messageTypes, false), cancellationToken, deleteOnIdle);
                    ExpectDeadLetters(consumerName.DeadLetterConsumerName(),
                        SubjectsOf(consumerType, messageTypes, true), deleteOnIdle);
                }
                else
                {
                    // Fail fast at startup if externally-managed topology is missing, rather than at
                    // the first receive.
                    await natsConnection.JetStream.GetConsumerAsync(natsConfiguration.StreamName, consumerName,
                        cancellationToken);
                }

                var name = consumerName;
                loops.Add(RunLoopAsync($"consumer {name}",
                    ct => ConsumeAsync(name, consumerType, ct), fault, loopsCts.Token));
            }

            loops.Add(RunLoopAsync("reply subscription", ReplyAsync, fault, loopsCts.Token));

            // Run until StopAsync/host shutdown cancels the token — same contract as
            // RabbitMqClient.StartAsync — or until a loop gives up and faults the connector.
            var cancelled = Task.Delay(Timeout.Infinite, cancellationToken);
            if (await Task.WhenAny(cancelled, fault.Task) == fault.Task)
                ExceptionDispatchInfo.Capture(await fault.Task).Throw();
            await cancelled;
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

    // Runs body until cancelled, retrying after failures. Once it has failed
    // ConsumeFailureThreshold times in a row it stops retrying and reports the last exception through
    // `fault`, which faults the whole connector: an ordinary blip (network drop, server restart) is
    // survived by retrying, but a loop that can't get back on its feet means the topology itself is
    // probably gone, and only a restart re-provisions it.
    private async Task RunLoopAsync(string name, Func<CancellationToken, Task> body,
        TaskCompletionSource<Exception> fault, CancellationToken token)
    {
        var failures = 0;
        while (!token.IsCancellationRequested)
        {
            var attemptStartedAt = DateTime.UtcNow;
            try
            {
                await body(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (NatsFailures.IsBrokerUnavailable(ex)) _monitor?.ReportDisconnected(ex);

                // The bodies run until something breaks, so a failure after a long healthy stretch
                // is a fresh incident, not the next in a streak — without this, unrelated blips
                // weeks apart would add up to the threshold.
                if (DateTime.UtcNow - attemptStartedAt > NatsConstants.ConsumeRetryDelay * 2) failures = 0;

                if (++failures >= NatsConstants.ConsumeFailureThreshold)
                {
                    _logger?.LogError(ex, "NATS {Loop} failed {Count} times in a row; faulting the connector",
                        name, failures);
                    fault.TrySetResult(ex);
                    return;
                }

                _logger?.LogWarning(ex, "NATS {Loop} failed ({Count}/{Max}); retrying", name, failures,
                    NatsConstants.ConsumeFailureThreshold);
                try
                {
                    await Task.Delay(NatsConstants.ConsumeRetryDelay, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    // NATS reconnects on its own, so a dropped connection isn't a failure the supervisor needs to
    // know about — these handlers are purely observational, same stance as RabbitMqClient's.
    private void HookConnectionEvents()
    {
        if (_connectionEventsHooked) return;
        _connectionEventsHooked = true;
        natsConnection.Connection.ConnectionDisconnected += (_, _) =>
        {
            _logger?.LogWarning("NATS connection lost; the client will reconnect automatically");
            _monitor?.ReportDisconnected(new NatsConnectionFailedException("The NATS connection was lost"));
            return default;
        };
        natsConnection.Connection.ConnectionOpened += (_, _) =>
        {
            _logger?.LogInformation("NATS connection established");
            _monitor?.ReportConnected();
            return default;
        };
    }

    // JetStream is opt-in on the server (nats-server -js / a jetstream {} config block). Without it
    // every stream/consumer request below gets "No responders" — true, but a poor pointer to the cause.
    private void EnsureJetStreamAvailable()
    {
        var info = natsConnection.Connection.ServerInfo;
        if (info is { JetStreamAvailable: false })
            throw new InvalidOperationException(
                $"The NATS server at {natsConnection.Connection.Opts.Url} (version {info.Version}) doesn't have " +
                "JetStream enabled, which FxLink.Nats requires. Start it with JetStream on (nats-server -js, or " +
                "`nats:latest -js` for the docker image).");
    }

    private void DetectServerCapabilities()
    {
        var version = natsConnection.Connection.ServerInfo?.Version;
        _supportsScheduling = Version.TryParse(version?.Split('-')[0], out var parsed) &&
                              parsed >= NatsConstants.MinSchedulingServerVersion;
        if (!_supportsScheduling)
            _logger?.LogWarning(
                "NATS server {Version} predates message scheduling (2.12): retries and delayed publishes will fail",
                version);
    }

    // A message type can override its subject via IMessageDefinition<TMessage>'s
    // MessageConfigurator.Name(...); a definition registered without a name (e.g. one that only
    // calls UseRawJsonSerializer()) falls back to the type-based default.
    private string ResolveMessageName(Type messageType)
    {
        var messageDefinition = serviceProvider.GetService(typeof(IMessageDefinition<>)
            .MakeGenericType(messageType)) as IMessageDefinition;
        var customName = messageDefinition?.MessageConfigurator.GetName();
        return customName is { Length: > 0 }
            ? NatsNamingExtensions.SanitizeSubject(customName)
            : messageType.GetSubjectName();
    }

    // A consumer can override its durable name via IConsumerConfigurator<TConsumer>.ReceiveEndpoint(...), and have the
    // server remove it once nothing has read from it for DeleteOnIdleTime (JetStream's InactiveThreshold).
    private IConsumerEndpointConfigurator ResolveEndpoint(Type consumerType) =>
        ((IConsumerConfiguratorResolver)serviceProvider
            .GetRequiredService(typeof(IConsumerConfiguratorResolver<>).MakeGenericType(consumerType)))
        .Resolve<IConsumerEndpointConfigurator>();

    private static string ResolveConsumerName(Type consumerType, IConsumerEndpointConfigurator endpoint) =>
        endpoint is null
            ? consumerType.GetConsumerName()
            : NatsNamingExtensions.SanitizeConsumer(EndpointName.Of(endpoint.Endpoint));

    public string GetSubject(Type messageType, string destination = null) =>
        $"{natsConfiguration.SubjectPrefix}.{_messageNamesByType.GetOrAdd(messageType, ResolveMessageName)}" +
        (destination is null ? "" : $".{destination}");

    // "_dlq" can't collide with a message subject: it would need a message type living in a
    // namespace literally named "_dlq".
    public string GetDeadLetterSubject(Type messageType, string destination = null) =>
        $"{natsConfiguration.SubjectPrefix}._dlq.{_messageNamesByType.GetOrAdd(messageType, ResolveMessageName)}" +
        (destination is null ? "" : $".{destination}");

    // The subject one consumer reads a message type on. A consumer with a destination (a Uri-addressed activity)
    // reads the subject of that destination only — the shared subject
    // would hand it everything addressed elsewhere.
    private string SubjectOf(Type consumerType, Type messageType, bool deadLetter)
    {
        var destination = ConsumerDestinations.Of(serviceProvider, consumerType, messageType);
        return deadLetter ? GetDeadLetterSubject(messageType, destination) : GetSubject(messageType, destination);
    }

    private string[] SubjectsOf(Type consumerType, IEnumerable<Type> messageTypes, bool deadLetter) =>
        [.. messageTypes.Select(t => SubjectOf(consumerType, t, deadLetter)).Where(s => s is not null)];

    // One stream captures every FxLink subject — message, dead-letter and scheduling-holder alike.
    // Created through the raw JetStream API because the typed StreamConfig has no way to enable
    // message schedules. Limits retention (bounded by MaxAge) rather than interest retention: a
    // scheduled message sits under a holding subject no consumer is interested in, and interest
    // retention would drop it on arrival, before it could ever fire.
    private async Task ProvisionStreamAsync(CancellationToken token)
    {
        var name = natsConfiguration.StreamName;
        var config = JsonSerializer.Serialize(new
        {
            name,
            subjects = new[] { $"{natsConfiguration.SubjectPrefix}.>" },
            retention = "limits",
            max_age = natsConfiguration.MaxAge.Ticks * 100L, // nanoseconds
            allow_msg_schedules = true,
            allow_msg_ttl = true
        });

        var created = await StreamApiAsync($"$JS.API.STREAM.CREATE.{name}", config, token);
        if (created.ErrorCode is null) return;
        if (created.ErrorCode != StreamNameInUse) throw created.ToException(name);

        var updated = await StreamApiAsync($"$JS.API.STREAM.UPDATE.{name}", config, token);
        if (updated.ErrorCode is not null) throw updated.ToException(name);
    }

    private const int StreamNameInUse = 10058;

    private async Task<StreamApiResult> StreamApiAsync(string apiSubject, string requestJson, CancellationToken token)
    {
        var reply = await natsConnection.Connection.RequestAsync(apiSubject, requestJson,
            requestSerializer: NatsUtf8PrimitivesSerializer<string>.Default,
            replySerializer: NatsUtf8PrimitivesSerializer<string>.Default, cancellationToken: token);
        using var document = JsonDocument.Parse(reply.Data ?? "{}");
        return document.RootElement.TryGetProperty("error", out var error)
            ? new StreamApiResult(error.GetProperty("err_code").GetInt32(),
                error.TryGetProperty("description", out var description) ? description.GetString() : null)
            : new StreamApiResult(null, null);
    }

    private readonly record struct StreamApiResult(int? ErrorCode, string Description)
    {
        public Exception ToException(string stream) =>
            new InvalidOperationException(
                $"Failed to provision NATS stream '{stream}': {Description} (code {ErrorCode}).");
    }

    private void ExpectDeadLetters(string consumerName, string[] subjects, TimeSpan deleteOnIdle)
    {
        foreach (var subject in subjects)
            _deadLetterConsumers.GetOrAdd(subject, _ => new ConcurrentDictionary<string, DeadLetterConsumer>())
                [consumerName] = new DeadLetterConsumer(subjects, deleteOnIdle);
    }

    // A consumer only receives what is published after it exists, so it has to be there before the dead letter is.
    // Made on every dead letter rather than once: it costs one call on an event that is rare, and it holds when the
    // server has removed the consumer for being idle (DeleteOnIdleTime) or lost it.
    public async Task EnsureDeadLetterConsumerAsync(Type messageType, string destination = null,
        CancellationToken token = default)
    {
        if (!_deadLetterConsumers.TryGetValue(GetDeadLetterSubject(messageType, destination), out var consumers))
            return;
        foreach (var (name, consumer) in consumers)
            await _monitor.RunAsync(() => ProvisionConsumerAsync(name, consumer.Subjects, token,
                consumer.DeleteOnIdle), NatsFailures.IsBrokerUnavailable);
    }

    private async Task ProvisionConsumerAsync(string consumerName, string[] filterSubjects, CancellationToken token,
        TimeSpan inactiveThreshold = default) =>
        await natsConnection.JetStream.CreateOrUpdateConsumerAsync(natsConfiguration.StreamName,
            new ConsumerConfig(consumerName)
            {
                FilterSubjects = filterSubjects,
                AckPolicy = ConsumerConfigAckPolicy.Explicit,
                // New, not All: a consumer only receives what's published after it exists, the same
                // as a queue that was only just bound to an exchange.
                DeliverPolicy = ConsumerConfigDeliverPolicy.New,
                MaxDeliver = natsConfiguration.MaxDeliver,
                AckWait = natsConfiguration.AckWait,
                MaxAckPending = natsConfiguration.MaxAckPending,
                // Zero keeps the consumer; otherwise the server removes it after that long without a reader.
                InactiveThreshold = inactiveThreshold
            }, token);

    // Pull-based like SQS, but the client library does the polling: ConsumeAsync keeps a batch of
    // up to MaxMsgs messages buffered and refills it as they're acked, and handles heartbeats itself.
    private async Task ConsumeAsync(string consumerName, Type consumerType, CancellationToken token)
    {
        var consumer = await natsConnection.JetStream
            .GetConsumerAsync(natsConfiguration.StreamName, consumerName, token);

        var messagesAsync = consumer.ConsumeAsync(serializer: NatsUtf8PrimitivesSerializer<string>.Default,
            opts: new NatsJSConsumeOpts { MaxMsgs = natsConfiguration.MaxAckPending },
            cancellationToken: token);

        await foreach (var message in messagesAsync)
            // Not awaited: MaxAckPending already caps how many can be in flight, so handlers run
            // concurrently instead of head-of-line blocking behind one slow message.
            _ = ProcessAndAckAsync(message, consumerType, token);
    }

    // Every message on this instance's inbox is a response to one of its own outstanding requests,
    // dispatched via ProcessResponseMessageAsync instead of ProcessMessageReceivedAsync (no
    // consumerType, no IConsumerConnector<TMessage> — it completes an in-process await instead).
    private async Task ReplyAsync(CancellationToken token)
    {
        await using var subscription = await natsConnection.Connection.SubscribeCoreAsync(ReplySubject,
            serializer: NatsUtf8PrimitivesSerializer<string>.Default, cancellationToken: token);
        // The round trip makes sure the server has the subscription before a request can ask for a reply on it.
        await natsConnection.Connection.PingAsync(token);
        _monitor?.ReportConnected();
        _ready.Set();

        await foreach (var message in subscription.Msgs.ReadAllAsync(token))
        {
            try
            {
                if (message.Data is { } body && ResolveResponseConnector(message.Headers) is { } connector)
                    await connector.ProcessResponseMessageAsync(body, token);
            }
            catch (Exception ex)
            {
                // Whoever was waiting on this response has its own timeout (Requester<TRequest>'s
                // CancelAfter), so there's nothing useful to retry — make it visible and move on.
                _logger?.LogCritical(ex, "Unhandled exception processing a response message");
            }
        }
    }

    private AbstractNatsConnector ResolveResponseConnector(NatsHeaders headers)
    {
        if (headers is null || !headers.TryGetValue(MessageTypeHeader, out var values) ||
            values.ToString() is not { Length: > 0 } messageTypeName)
            return null;

        // Only a Result<TResponse> some request in this process is waiting on — never Type.GetType.
        var resultType = _responseSetter.ResolveResultType(messageTypeName);
        var connectorType = resultType is null ? null : typeof(IClientConnector<>).MakeGenericType(resultType);
        return connectorType is null ? null : (AbstractNatsConnector)serviceProvider.GetRequiredService(connectorType);
    }

    private AbstractNatsConnector ResolveConsumedConnector(INatsJSMsg<string> message)
    {
        var messageType = _messageTypesBySubject.GetValueOrDefault(message.Subject) ??
                          _messageTypeResolver.Resolve(GetMessageTypeHeader(message.Headers));
        return messageType is null
            ? null
            : serviceProvider.GetService(typeof(IClientConnector<>).MakeGenericType(messageType)) as
                AbstractNatsConnector;
    }

    private static string GetMessageTypeHeader(NatsHeaders headers) =>
        headers is not null && headers.TryGetValue(MessageTypeHeader, out var values) ? values.ToString() : null;

    private async Task ProcessAndAckAsync(INatsJSMsg<string> message, Type consumerType, CancellationToken token)
    {
        try
        {
            if (message.Data is { } body)
            {
                if (ResolveConsumedConnector(message) is { } connector)
                {
                    var replyTo = message.Headers?.TryGetValue(ReplyToHeader, out var reply) is true
                        ? reply.ToString()
                        : null;
                    await connector.ProcessMessageReceivedAsync(body, consumerType, replyTo, token);
                }
                else
                    // Redelivering it would never change the outcome — ack it below, but make the drop visible.
                    _logger?.LogWarning(
                        "Dropping a message with no matching consumer. Subject={Subject} MessageType={MessageType}",
                        message.Subject, GetMessageTypeHeader(message.Headers));
            }
        }
        catch (Exception ex)
        {
            // RetryPipelineBehavior already owns retry/dead-letter handling and never rethrows in
            // the normal case — reaching here means that mechanism itself failed.
            _logger?.LogCritical(ex, "Unhandled exception escaped the consumer pipeline for subject {Subject}",
                message.Subject);

            // With RequeueOnFailure configured, nak it so JetStream redelivers it after the delay once the
            // dependency recovers; MaxDeliver bounds the loop. Otherwise ack it below to avoid an
            // uncontrolled redelivery loop; the failure is then only visible via this log.
            if (natsConfiguration.RequeueOnFailureDelay is { } requeueDelay)
            {
                try
                {
                    await message.NakAsync(delay: requeueDelay, cancellationToken: CancellationToken.None);
                }
                catch (Exception nakEx)
                {
                    // Unacked, so JetStream still redelivers it once AckWait expires.
                    _logger?.LogWarning(nakEx, "Failed to nak message on subject {Subject}", message.Subject);
                }

                return;
            }
        }

        // CancellationToken.None deliberately: a message that was already handled must still be
        // acked even if the caller's token was just cancelled, or it's redelivered on restart.
        try
        {
            await message.AckAsync(cancellationToken: CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to ack message on subject {Subject}", message.Subject);
        }
    }

    public Task PublishAsync(string subject, string messageBody, string messageTypeName, Guid? messageId = null,
        string replyTo = null, IReadOnlyDictionary<string, string> headers = null, CancellationToken token = default) =>
        SendAsync(() => PublishCoreAsync(subject, messageBody, messageTypeName, messageId, replyTo, headers, token));

    // The headers of the message as NATS carries them: the ones let out of the body first, then the ones FxLink
    // itself reads, which therefore win. A NATS header value is one line (the protocol ends it at a line break), so
    // a stack trace is joined into one.
    // A NATS header name can't hold a space, a colon or a control character; a header named so is left out rather than
    // failing the publish.
    private static bool IsValidHeaderName(string name) =>
        name.Length > 0 && name.All(c => c > ' ' && c != ':' && c < 127);

    private static NatsHeaders CreateHeaders(IReadOnlyDictionary<string, string> exposed, string messageTypeName)
    {
        var headers = new NatsHeaders();
        if (exposed is not null)
            foreach (var (name, value) in exposed)
                if (IsValidHeaderName(name))
                    headers[name] = value.ReplaceLineEndings(" | ");
        headers[MessageTypeHeader] = messageTypeName;
        return headers;
    }

    private async Task PublishCoreAsync(string subject, string messageBody, string messageTypeName, Guid? messageId,
        string replyTo, IReadOnlyDictionary<string, string> exposed, CancellationToken token)
    {
        // The message type is read back on receive to resolve which IClientConnector<TMessage> to dispatch into.
        var headers = CreateHeaders(exposed, messageTypeName);
        if (replyTo is { Length: > 0 }) headers[ReplyToHeader] = replyTo;

        var ack = await natsConnection.JetStream.PublishAsync(subject, messageBody,
            serializer: NatsUtf8PrimitivesSerializer<string>.Default,
            opts: messageId is { } id ? new NatsJSPubOpts { MsgId = id.ToString() } : null,
            headers: headers, cancellationToken: token);
        ack.EnsureSuccess();
    }

    public Task<bool> HasConsumerForAsync(string subject, CancellationToken token = default) =>
        _monitor.RunAsync(() => HasConsumerForCoreAsync(subject, token), NatsFailures.IsBrokerUnavailable);

    private async Task<bool> HasConsumerForCoreAsync(string subject, CancellationToken token)
    {
        await foreach (var consumer in natsConnection.JetStream.ListConsumersAsync(natsConfiguration.StreamName, token))
        {
            var config = consumer.Info.Config;
            if (config.FilterSubject == subject || config.FilterSubjects?.Contains(subject) == true) return true;
        }

        return false;
    }

    public Task PublishScheduledAsync(string targetSubject, string messageBody, string messageTypeName,
        TimeSpan delay, IReadOnlyDictionary<string, string> headers = null, CancellationToken token = default) =>
        SendAsync(() => PublishScheduledCoreAsync(targetSubject, messageBody, messageTypeName, delay, headers, token));

    private async Task PublishScheduledCoreAsync(string targetSubject, string messageBody, string messageTypeName,
        TimeSpan delay, IReadOnlyDictionary<string, string> exposed, CancellationToken token)
    {
        if (!_supportsScheduling)
            throw new NotSupportedException(
                "Delayed delivery (retry backoff, delayed publish) needs NATS server 2.12 or newer for " +
                "message scheduling.");

        // Rounded up to whole seconds — the schedule header only carries second precision.
        var at = DateTime.UtcNow.Add(delay).AddSeconds(1).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var headers = CreateHeaders(exposed, messageTypeName);
        headers["Nats-Schedule"] = $"@at {at}";
        headers["Nats-Schedule-Target"] = targetSubject;
        var ack = await natsConnection.JetStream.PublishAsync(
            $"{natsConfiguration.SubjectPrefix}._sched.{Guid.NewGuid():N}", messageBody,
            serializer: NatsUtf8PrimitivesSerializer<string>.Default,
            headers: headers, cancellationToken: token);
        ack.EnsureSuccess();
    }

    public Task PublishReplyAsync(string replySubject, string messageBody, string messageTypeName,
        IReadOnlyDictionary<string, string> headers = null, CancellationToken token = default) =>
        SendAsync(async () => await natsConnection.Connection.PublishAsync(replySubject, messageBody,
            headers: CreateHeaders(headers, messageTypeName),
            serializer: NatsUtf8PrimitivesSerializer<string>.Default, cancellationToken: token));

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        // The connection is owned (and disposed) by INatsConnectionProvider, the loops end with the token
        // StartAsync was given, and the shared durable consumers are meant to outlive this instance. Only
        // this instance's own consumers go; if that fails, the server removes them once idle.
        foreach (var consumerName in _instanceConsumers.Keys)
        {
            try
            {
                await natsConnection.JetStream.DeleteConsumerAsync(natsConfiguration.StreamName, consumerName,
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to delete NATS consumer {Consumer} on shutdown", consumerName);
            }
        }

        _instanceConsumers.Clear();
    }
}
