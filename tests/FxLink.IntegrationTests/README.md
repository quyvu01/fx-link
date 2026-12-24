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
| NATS JetStream | Must already run on `localhost:4222` (`-js`) | Not in CI yet |
| SQS/SNS | A LocalStack must already run on `localhost:4567` | Not in CI yet. Command below |
| Azure Service Bus | No test here, there is no working local emulator | |

All you need for RabbitMQ and PostgreSQL is a running Docker. To use servers that already exist (a CI service
container, a shared database) set `FXLINK_RABBITMQ_HOST` (with `FXLINK_RABBITMQ_AMQP_PORT` and
`FXLINK_RABBITMQ_MANAGEMENT_PORT`) or `FXLINK_POSTGRES_CONNECTION`; nothing is started then.

**A missing broker fails the test.** It used to return early and count as a pass, which made an empty run look green.

Tests carry a `Broker` trait (`RabbitMq`, `Nats`, `Sqs`) or a `Database` trait (`Postgres`), so a run can be narrowed:

```bash
dotnet test tests/FxLink.IntegrationTests -f net11.0 --filter "Broker=RabbitMq"
dotnet test tests/FxLink.IntegrationTests -f net11.0 --filter "Database=Postgres"
dotnet test tests/FxLink.IntegrationTests -f net11.0 --filter "Broker!=Nats&Broker!=Sqs"   # what CI runs
```

Recreate the LocalStack container for the SQS tests if it is missing (SNS needs `SQS_ENDPOINT_STRATEGY=path` and
`LOCALSTACK_HOST` set to the real external port, or returned queue URLs point at the wrong host and port and nothing a
test publishes will ever be received):

```bash
docker run -d --name fxlink_localstack_test -p 4567:4566 \
  -e SERVICES=sns,sqs \
  -e DEFAULT_REGION=us-east-1 \
  -e LOCALSTACK_HOST=localhost:4567 \
  -e SQS_ENDPOINT_STRATEGY=path \
  localstack/localstack:3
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
| Chaos: a message committed while the broker is unreachable is sent when it comes back | `ChaosReliabilityTests` (regression: a short outage used to dead-letter the messages for good) |
| Retry: a failing consumer is tried again after its waits, and a message that cannot succeed is dead-lettered once | `RetryReliabilityTests` |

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
- NATS and SQS don't have their own outage (`BrokerProxy`) tests yet, only RabbitMQ does.
- Two quirks worth knowing if you extend this suite against the same local brokers: (1) LocalStack's
  SQS long-poll (`WaitTimeSeconds=20`) doesn't reliably wake early when a message arrives mid-wait
  the way real SQS does — budget noticeably more than 20s for anything that waits on SQS delivery;
  (2) a publish call returning without throwing does NOT prove the target exchange/topic exists yet
  for RabbitMQ or SQS — confirm readiness with a real round-trip (publish-then-wait-for-consumption),
  not just "the publish call didn't throw".
