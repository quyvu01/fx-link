# Release notes

## 5.0.1

A patch on 5.0.0: one new option for Azure Service Bus and one for SQS, a fix to how SQS handles a batch, the
documentation of what an upgrade from 4.x leaves to do on the broker, and, added before it was published, tracing and
metrics and two small additions to the routing slip builders.

### Azure Service Bus

- **`AdministrationConnectionString(...)`.** The Service Bus emulator serves its administration API on a port of its own
  (5300), apart from AMQP (5672), and FxLink built both of its clients from one connection string, so `AutoProvision(true)`
  could not work against it. The new option names the connection string entities are created with; it defaults to the
  `ConnectionString`, so nothing changes unless it is set, and it cannot be combined with `Namespace(...)`.
- **Minimum `Azure.Messaging.ServiceBus` is 7.20.1** (it was 7.18.0). The administration client of 7.18.0 cannot reach
  the emulator (an SSL error). Applications that pin a lower version have to update it.

### SQS

- **`MaxConcurrentMessages(n)`** (default 10). A queue was read in batches of ten and the next receive waited for the
  whole batch, so one slow message held up the nine received with it, and the messages of a batch that could not be
  handled yet waited, invisible to the other instances, until they were. A queue is now asked for as many messages as there
  are free places, a place is free again as soon as its message is handled, and the rest stay on the queue for the other
  instances. With the default the most that is handled at once is what a batch was, but the next receive no longer waits
  for the slowest message.
- A failure to finish handling one message is logged and the queue goes on; it used to end the loop of that queue.

### Tracing and metrics

FxLink makes `System.Diagnostics` activities and `System.Diagnostics.Metrics` instruments, so a trace goes on from a
request through the outbox, the broker and every consumer, retry, routing slip and state machine it reaches. Nothing
changes until an `ActivityListener` (for instance OpenTelemetry) listens to the source `FxLink` or the meter `FxLink`;
with none, what is done per message is a check that nothing listens.

- **Spans** for a publish (producer), a consume (consumer), a request (client), the dispatch of an outbox message, a
  routing slip activity (execute and compensate), a state machine event, and what the EF Core provider asks of the
  database. A failure is on its span as an `exception` event and an error status; a retry, a dead letter and a message the
  inbox found handled before show as the `fxlink.consume.outcome` of the span.
- **Propagation** is W3C trace context (`traceparent`, `tracestate`, `baggage`) in the headers of the message, so it is the
  same on every transport, and `context.Headers` shows it. A batch is a span of its own with a link to the trace of each
  message in it.
- **The outbox continues the trace without a schema change**: the headers are stored with the message, and the dispatcher
  starts its span as a child of the span that stored it, so the trace is whole even when the broker was down for an hour.
- **Metrics**: `messaging.client.sent.messages`, `messaging.client.consumed.messages`, `messaging.publish.duration`,
  `messaging.process.duration`, `fxlink.outbox.dispatched` and `fxlink.outbox.dispatch.duration`.
- `ISqsClient.GetTopicName(...)` is new (the name of the topic a message goes to, without asking SNS).

See [docs/telemetry.md](docs/telemetry.md). The samples now send their traces and metrics to OpenTelemetry
(`samples/k8s/observability.yaml` runs a collector and Jaeger on Kubernetes).

### Routing slips

- **`SetVariables(...)`** on `IRoutingSlipBuilder` and `IItineraryBuilder` sets several variables at once, replacing the
  ones of the same key. These are new members of public interfaces: code that implements them itself has to add them.
- **A step from an anonymous object.** `AddActivity<TArguments>(new { ... })` on a slip or on a revised itinerary makes
  the arguments from the properties of the object, and `AddActivity(uri, arguments)` is now also there for an itinerary.

### Documentation

- [docs/upgrading-to-5.md](docs/upgrading-to-5.md): how to remove the bindings of the 4.x delay exchanges on RabbitMQ (a
  delayed message arrives twice until they are gone), the `RedrivePolicy` of SQS queues, and routing slips in flight.
- [docs/reliability.md](docs/reliability.md): retry, dead letters, long handlers and outages, by transport.

### Tests

- `AutoProvision(true)` against the Service Bus emulator, with the administration connection string.
- SQS: the number of messages handled at once never passes `MaxConcurrentMessages`.
- `ServiceBusSmokeTests` is removed; `ServiceBusLifecycleTests` covers the same ground.

## 5.0.0

A major version: routing slips and the consumer endpoint API changed in ways that need small edits in code written
against 4.1.0. Everything else is additive.

### Breaking changes

- **Routing slip builder.** `IRoutingSlipBuilder.AddArgument` is now `AddActivity`, and `SetVariable` is now
  `AddVariable`. `AddActivity` rejects a null argument and `AddVariable` a blank key.
- **Routing slip results.** `IExecuteResult.IsCompleted` is gone: an activity result is created with `Completed`,
  `Fault`, `Terminate` or `ReviseItinerary` and the slip reads its state from there.
- **Routing slip events.** A slip publishes a single `RoutingSlipEvent` with a `Kind`
  (`RoutingSlipEventKind`, a flags enum), and the event goes to every consumer of `RoutingSlipEvent`. The per-event
  `Destination<TMessage>` option and the destination of a subscription are removed. `AddSubscription` takes only the
  kinds to receive: `AddSubscription(RoutingSlipEventKind events = All)`. `RoutingSlipEventKind.Compensated` is
  removed; a faulted slip ends with `Faulted`.
- **Failed compensation.** When a compensation fails, the rollback stops there; the entries before it are not
  compensated, and the slip ends with `CompensationFailed`.
- **Consumer endpoints.** The transport-specific `ReceiveEndpoint(string)` extensions (RabbitMQ, SQS) and their
  definition types are replaced by one `IConsumerConfigurator<T>.ReceiveEndpoint(Uri, Action<IReceiveEndpointConfigurator>)`
  in core, read by all four transports.
- **Routing slip state travels in the message body.** The itinerary, the activity log and the variables of a slip used
  to be headers; they are now part of the message (`RoutingSlipMessageWrapped<TMessage>`), and only the tracking number
  and the subscription stay in headers. A header on a broker is limited in size and in number (ten attributes on SQS),
  which a long itinerary exceeded. The header keys that carried the slip are removed, and an activity consumer is a
  consumer of the wrapped message, one per message type. **A slip that is in flight when the application is upgraded
  cannot be read by the new version**: let the slips of 4.x finish before upgrading.

### Changed: what a transport declares, and when

A queue or an exchange used only when something goes wrong is no longer made for every consumer when it starts. It is
made by the first message that needs it, so a message that is never retried, dead-lettered or delayed costs the broker
nothing for it. This changes what an operator sees on the broker: **a dead-letter queue does not exist until a message
is dead-lettered**, so an alert on its depth has to treat a missing queue as empty.

- **RabbitMQ.** The retry exchange and queue, the dead-letter exchange and queue, and the delay exchange are declared by
  the first retry, dead letter or delayed publish. The delay exchange (`x-delayed-message`) is now bound to the
  exchange of the message instead of the queues of its consumers, so whoever publishes the delayed message can declare it
  without knowing them. **When upgrading a running system the delay exchanges of 4.x are still bound to the queues of
  the consumers, and a delayed message then arrives twice, through the old and the new binding, until the old bindings
  are removed.** Remove them (the bindings of the `.delay` exchanges to queues) as part of the upgrade.
- **NATS.** The durable consumer that keeps the dead letters of a consumer (`{consumer}-deadletter`) is made by the
  first dead letter. It has to exist before the message is parked, since a consumer only receives what is published
  after it exists, so it is made before every dead letter (one idempotent call), which also covers a consumer the
  server removed for being idle.
- **SQS.** SQS's own redrive (a `RedrivePolicy`) needs the dead-letter queue to exist beforehand, so it is no longer
  used. A message received more often than `MaxReceiveCount` allows (default 5) is moved by FxLink to the
  `{queue}-deadletter` queue, which is made by the first message moved to it: it is copied there first, with its
  attributes and an `x-dead-letter-reason` attribute, and only then deleted from its queue. The move happens when a
  consumer receives the message, so a message that crashes every instance waits on its queue until one is running.
  The queues of 4.x keep their `RedrivePolicy`, which still works with the same dead-letter queue; remove it to leave
  only the new mechanism. The dead-letter redrive of the AWS console does not apply to queues made by 5.0.0.
- **Azure Service Bus.** Unchanged: its dead-letter queue is part of every subscription and a delay is a scheduled
  message.

### New

- **Routing slips.**
  - `Terminate()` ends a slip early without a fault; the steps after it are skipped.
  - `ReviseItinerary(...)` lets an activity change the steps after it, and a `Revised` event reports the previous and
    the new steps. `IItineraryBuilder` can add activities and variables and keep the remaining steps
    (`AddActivitiesFromSourceItinerary`).
  - A slip has a tracking number (`AddTrackingNumber`) and an opt-in subscription to its events.
  - Steps addressed by a `Uri` are routed to an exchange, SNS topic, NATS subject or Service Bus topic of their own
    destination, and a warning is logged when a message is published to a destination nobody listens on.
- **Endpoints that delete themselves.** `AutoDeleteOnIdle(TimeSpan?)` on a consumer endpoint removes it after it has
  been idle: RabbitMQ `x-expires`, NATS `InactiveThreshold`, Service Bus `AutoDeleteOnIdle` (at least 5 minutes, otherwise
  an `ArgumentOutOfRangeException`), SQS at shutdown (best effort). The default idle time is 5 minutes.
- **Samples.** The samples are rebuilt as small clusters, each a solution of its own with a Contracts project and one
  project per service, on RabbitMQ and PostgreSQL (`samples/`): PubSub, RequestReply, RoutingSlip (five scenarios),
  StateMachine, OutboxInbox, JobConsumer and Pipeline. The services have Swagger UI and the stateful ones use EF Core
  migrations.
- **Message headers on the broker.** Besides the body, a published message now carries its headers where the broker
  shows them, so a consumer that doesn't use FxLink, or the broker's own console, can read them without parsing the body:
  `x-message-id`, `x-correlation-id`, `x-sent-time`, the retry count, the delivery kind and every header the message
  carries, as AMQP headers (RabbitMQ), NATS headers, Service Bus application properties and SQS message attributes. RabbitMQ also sets the
  `MessageId`, `CorrelationId`, `ContentType` and `Timestamp` properties, and Service Bus its `CorrelationId`. A
  dead-lettered message carries why as `x-fault-type`, `x-fault-message` and `x-fault-stacktrace`. A value is cut at
  16383 characters, and the large state of a routing slip (itinerary, activity log, variables) stays in the body. The
  body is still where FxLink reads its own headers from. The delayed-publish path of RabbitMQ no longer copies the raw
  context headers into the AMQP headers; it goes through the same code as every other publish. A queue takes ten
  message attributes at most, so on SQS the message type and reply address come first and a message with more headers than
  fit has the rest left out, with a warning; `AllowTransportHeader((name, value) => ...)` on the SQS configurator chooses
  which headers are copied, as in MassTransit. An attribute name SQS refuses is left out instead of failing the publish.

### Fixes

- **RabbitMQ publish pool:** a publish that found its channel closed tried to replace it while the broker was still
  unreachable, failed, and never returned the dead channel; every failed publish shrank the pool until reads blocked
  forever, so requests never recovered after an outage. A channel that cannot be replaced stays in the pool and one found
  closed is replaced before it is used.
- **Service Bus, a delivery that fails outside the retry:** it is abandoned with `x-fault-type`, `x-fault-message` and
  `x-fault-stacktrace` as properties, so the dead-letter queue shows why it ended up there. A delivery whose lock is
  already gone (`MessageLockLost`, `SessionLockLost`, or `LockedUntil` in the past) is no longer abandoned, which could
  only fail: the broker has already made it available again.
- **SQS, a handler that runs longer than the visibility timeout:** the message was received again by another reader
  while the first handler was still working on it. The visibility is now extended while the handler runs (every 70%
  of the timeout of the queue, for up to the 12 hours SQS allows), and stops before the message is deleted or given back.

- **State machines:** `Response` and `ResponseAsync` always threw because the reply context had no service provider,
  so the requester waited for its timeout.
- **Outbox:** the dispatcher used one `IOutboxStore` for all partitions at the same time. With EF Core that is one
  `DbContext` shared by several tasks; it failed with "A second operation was started" and sent messages again. Each
  partition now has a scope of its own.
- **Outbox and a broker outage:** the dispatcher counted a send that failed because the broker was unreachable as an
  attempt at the message, and after `MaxAttemptsBeforeDeadLetter` (5) dead-lettered it for good, so a broker gone for a
  few seconds (about 10 with the default poll) lost everything committed meanwhile. Now one place, the new
  `IBrokerConnectionMonitor` (state: `Unknown`, `Connected`, `Disconnected`), knows whether the broker can be reached.
  Every transport reports what it learns from its own events (RabbitMQ and NATS connection events), from every send
  and receive it makes (all four), and from a start that fails because the broker cannot be reached. The supervisor
  does not report: it restarts a connector that faulted, and a connector can fault for a wrong declaration or a revoked
  permission with the broker perfectly reachable. A send that fails because
  the broker cannot be reached, or because the topic or queue it needs is missing or disabled, is raised by every
  transport as one exception type, `BrokerUnavailableException` (the original is inside), and is kept without counting
  an attempt, even when it is the only message waiting. While the monitor says `Disconnected` the dispatcher tries one
  partition per tick as a probe, and sends everything again when it goes through. A send that takes longer than the new
  `SendTimeout` (30 seconds by default) is cancelled and treated the same way. One message that keeps failing on its own
  is still dead-lettered. `ServerSupervisor` gets a read-only `Connection` property for the same state.
- **Supervision:** the four transport supervisor workers were copies of each other; they are one
  `ConnectorSupervisorWorker` now, and the supervisor can be given the monitor.
- **Outbox ordering:** the messages one handler published together could be sent in another order than it published them
  (EF Core sorts the rows of one `SaveChanges` by key, and the outbox row ids were random inside a millisecond). The ids
  now increase in the order they are made.
- **In-memory transport:** messages published in a burst could be lost.
- **NATS:** the schedule time is formatted with the invariant culture.
- **SQS:** consumers are null-safe with the collections of AWSSDK 4.

### Tests and CI

- Azure Service Bus is tested against its emulator (`Testcontainers.ServiceBus`): lifecycle with restarts, failures and
  the dead-letter queue, headers, routing slip destinations, and outages. The emulator serves its administration API on
  a port of its own, so these tests declare the topology from `IServiceBusTopologyExporter` and run FxLink with
  `AutoProvision(false)`; `AutoProvision(true)` does not work against the emulator, and its administration client
  needs `Azure.Messaging.ServiceBus` 7.20.1 or later.
- The integration tests start RabbitMQ and PostgreSQL themselves (Testcontainers) and run in CI on `net8.0`,
  `net9.0`, `net10.0` and `net11.0`. A broker that cannot be reached fails a test instead of passing it.
