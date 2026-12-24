# FxLink.IntegrationTests

Tests that run against real brokers and a real database instead of mocks (see
`docs/lessons-from-fxmap.md` section 4 for why: a mocked channel or connection cannot reproduce what an actual
outage, restart or long-poll does). They run in CI on every target framework (the `integration` job in
`.github/workflows/build-publish.yml`) and a failing one blocks publishing.

## What the tests start

| Needs | How | Notes |
|---|---|---|
| RabbitMQ | The tests start it (Testcontainers, image `masstransit/rabbitmq`, with the delayed-message plugin) | One container for the whole run, random ports, removed at exit. `Support/RabbitMqBroker.cs` |
| PostgreSQL | The tests start it (Testcontainers, `postgres:16-alpine`) | One container, and a new database per test. `Support/PostgresDatabase.cs` |
| NATS JetStream | The tests start it (Testcontainers, `nats:2.12-alpine` with `-js`; 2.12 is the first with message scheduling) | One container for the run. `Support/NatsBroker.cs`, override with `FXLINK_NATS_HOST` and `FXLINK_NATS_PORT` |
| SQS/SNS | The tests start it (Testcontainers, `localstack/localstack:3` with SNS and SQS) | One container for the run, on a port chosen before it starts because LocalStack puts its own address into queue URLs. `Support/SqsBroker.cs`, override with `FXLINK_LOCALSTACK_URL` |
| Azure Service Bus | No test here, there is no working local emulator | |

All you need for RabbitMQ, NATS, SQS and PostgreSQL is a running Docker. To use servers that already exist (a CI service
container, a shared database) set `FXLINK_RABBITMQ_HOST` (with `FXLINK_RABBITMQ_AMQP_PORT` and
`FXLINK_RABBITMQ_MANAGEMENT_PORT`) `FXLINK_NATS_HOST`/`FXLINK_NATS_PORT`, `FXLINK_LOCALSTACK_URL` or `FXLINK_POSTGRES_CONNECTION`; nothing is started then.

**A missing broker fails the test.** It used to return early and count as a pass, which made an empty run look green.

Tests carry a `Broker` trait (`RabbitMq`, `Nats`, `Sqs`) or a `Database` trait (`Postgres`), so a run can be narrowed:

```bash
dotnet test tests/FxLink.IntegrationTests -f net11.0 --filter "Broker=RabbitMq"
dotnet test tests/FxLink.IntegrationTests -f net11.0 --filter "Database=Postgres"
dotnet test tests/FxLink.IntegrationTests -f net11.0 --filter "Category!=Load"   # what CI runs
```

A LocalStack that you start yourself (for the `FXLINK_LOCALSTACK_URL` override) needs `SQS_ENDPOINT_STRATEGY=path` and
`LOCALSTACK_HOST` set to the real external port, or the queue URLs it returns point at the wrong host and port and nothing
a test publishes will ever be received:

```bash
docker run -d --name fxlink_localstack_test -p 4567:4566 \
  -e SERVICES=sns,sqs \
  -e DEFAULT_REGION=us-east-1 \
  -e LOCALSTACK_HOST=localhost:4567 \
  -e SQS_ENDPOINT_STRATEGY=path \
  localstack/localstack:3
FXLINK_LOCALSTACK_URL=http://localhost:4567 dotnet test tests/FxLink.IntegrationTests -f net11.0 --filter "Broker=Sqs"
```

## Reliability guarantees (`Reliability/`)

Each test starts a whole application (`Support/ReliabilityHost.cs`: its own RabbitMQ virtual host and PostgreSQL
database, every hosted service running) and checks a promise the library makes. They carry `[Trait("Guarantee", ...)]`.

| Guarantee | Proven by |
|---|---|
| Outbox: a message is sent only if its transaction commits | `OutboxReliabilityTests` |
| Outbox: every committed message is sent exactly once, even with many partitions at once | `OutboxReliabilityTests` (regression: the dispatcher shared one `DbContext`) |
| Outbox: what one handler publishes arrives in the order it was published | `OutboxReliabilityTests` (regression: ids that were random inside a millisecond reordered the rows) |
| Inbox: a message delivered more than once, or again after a restart, is handled once | `InboxReliabilityTests` |
| Chaos: two instances dispatching one outbox send every message exactly once | `ChaosReliabilityTests` |
| Chaos: a process killed while dispatching loses nothing; another instance sends the rest after the lease expires | `ChaosReliabilityTests` (starts `FxLink.IntegrationTests.CrashHost` as a child process and kills it) |
| Chaos: a message committed while the broker is unreachable is sent when it comes back, even a single one, and when the application started while the broker was down (RabbitMQ, NATS and SQS; Service Bus only by the unit tests of what it recognises as an outage) | `ChaosReliabilityTests`, `NatsOutageTests`, `SqsOutageTests` (regression: a short outage used to dead-letter the messages for good) |
| Retry: a failing consumer is tried again after its waits, and a message that cannot succeed is dead-lettered once | `RetryReliabilityTests` |

## Load tests (`Category=Load`)

`Reliability/LoadTests.cs` pushes volume through the library on real RabbitMQ and PostgreSQL, checks that nothing was
lost or duplicated, and writes the numbers with a description of the machine (`Support/LoadReport.cs`, one JSON file per
scenario in `FXLINK_LOAD_RESULTS` or `load-results/` next to the test assembly). They run every night
(`.github/workflows/nightly.yml`), not on every push. The assertions on speed are floors far below the figures, so they
catch a collapse; the figures are what to read.

Measured on a MacBook (8 logical cores, .NET 11.0.1, RabbitMQ and PostgreSQL 16 in containers on the same machine, the
consumer and the publishers in one process). A hosted CI runner is slower and noisier.

| Scenario | Throughput | Latency (publish to consume) |
|---|---|---|
| Publish directly, 20,000 messages, 32 publishers | 3,300 to 4,600 per second | p50 6 to 8 ms, p99 13 to 34 ms |
| Outbox, 2,000 orders, each its own transaction and partition | 205 per second sent (2,500 per second committed) | backlog: p50 4 s |
| Outbox, 5,000 messages, 100 handlers publishing 50 each (one partition per handler) | 1,050 to 1,120 per second | p50 2.3 s, p99 3.5 s |

What the numbers say:

- Direct publishing is bound by the broker round trip, not by the library.
- The outbox sends messages much more slowly than they are committed when every message is its own partition: the
  dispatcher takes up to `MaxPartitionsPerTick` (20) partitions per poll and waits for all of them before the next
  poll, and each partition costs a lease, a read, the send, a delete and a lease release. Turning off the wait for the
  disk (`FXLINK_POSTGRES_ASYNC_COMMIT=1`) changes it by about 5%, so it is the number of round trips and the poll
  barrier, not the disk. Messages of one partition are sent about 5 times faster than the same number in separate
  partitions.
- `MaxPartitionsPerTick` is also how many PostgreSQL connections the dispatcher uses at once: 200 exhausts a default
  server (`too many clients`).
- Messages published outside a handler (a web request) each get their own correlation id, so each is its own partition and
  there is no order between them; the messages of one handler share one.

## What's here

- `RabbitMqLifecycleTests`, `NatsLifecycleTests`, `SqsLifecycleTests` — start/request-or-publish/
  stop, three times in a row (docs/lessons-from-fxmap.md section 3). `SqsLifecycleTests` is the
  direct regression test for the `SqsClient` fix in this change (the duplicate queue-url list entry
  on every restart) — it reverts cleanly to failing (`Count` 3 instead of 1) against the pre-fix
  `SqsClient.cs`, confirmed by temporarily reverting it during this change.
- `RabbitMqOutageTests` — `BrokerProxy` cuts the real connection for 3s and restores it; a request
  succeeds again afterward. This is the FxMap bug the lessons doc is named after (section 2: a
  server-named reply queue renamed after `AutomaticRecoveryEnabled` reconnects) — FxLink's existing
  `QueueNameChangedAfterRecoveryAsync` handler is what makes this pass.
- `RabbitMqConcurrencyTests` — 200 concurrent requests, each must get back its own payload (section
  6: proves `ea.Body` isn't read after the handler that owns it returns).
- `RabbitMqLoadTests` — 3000 concurrent publishes, all consumed exactly once within a time bound
  (the user's own "load test" ask; no FxMap-doc precedent for this one).
- `BrokerProxy` (`Support/BrokerProxy.cs`) — a ~180-line TCP forwarder (`Cut()`/`Restore()`), written
  for this suite rather than copied from FxMap's version (that's in a separate repo this session
  didn't have access to).

## Known gaps

- Azure Service Bus: no test here, no working local broker (see the design doc).
- The "orphaned poller from a mid-setup exception" half of the SqsClient fix (see
  `docs/lessons-from-fxmap.md` section 3) isn't directly exercised — only the simpler "duplicate
  queue-url list entry on every restart" half is (`SqsLifecycleTests`), since forcing a mid-setup
  failure needs fault injection this suite doesn't have yet.
- Cancellation/timeout scenarios for `IRequester<T>` (section 5 — caller cancels while the owner is
  slow; owner slower than the timeout, late replies don't mix up with other requests) aren't
  implemented yet.
- Azure Service Bus has no outage test: there is no working local emulator, so only the classification of its exceptions is tested.
- Two quirks worth knowing if you extend this suite against the same local brokers: (1) LocalStack's
  SQS long-poll (`WaitTimeSeconds=20`) doesn't reliably wake early when a message arrives mid-wait
  the way real SQS does — budget noticeably more than 20s for anything that waits on SQS delivery;
  (2) a publish call returning without throwing does NOT prove the target exchange/topic exists yet
  for RabbitMQ or SQS — confirm readiness with a real round-trip (publish-then-wait-for-consumption),
  not just "the publish call didn't throw".
