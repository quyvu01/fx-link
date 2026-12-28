# FxLink samples

Each folder is a small solution of its own (open the `.slnx` inside it), made of a `Contracts` project and one
project per service. They all run on RabbitMQ and reference the library projects in `src`, so a sample always runs
against the code next to it.

| Cluster | What it shows | Services |
|---|---|---|
| [`PubSub`](PubSub) | One publish, a copy for every consumer type | Publisher, Email, Analytics |
| [`RequestReply`](RequestReply) | `IRequester<T>` and `ResponseAsync` with a timeout | Catalog (asks), Pricing (answers) |
| [`RoutingSlip`](RoutingSlip) | Steps across services, picked by an `OrderScenario`: happy path, revise, terminate, compensate, and a step reached by queue name | Orders, Inventory, Payments |
| [`StateMachine`](StateMachine) | A saga on EF Core + PostgreSQL: correlation, schedule, request, activity, observer | Reservations, Warehouse |
| [`OutboxInbox`](OutboxInbox) | Transactional outbox and idempotent inbox on EF Core + PostgreSQL | Orders, Billing |
| [`JobConsumer`](JobConsumer) | Long-running jobs with persisted state on EF Core + PostgreSQL | Videos |
| [`Pipeline`](Pipeline) | Retry, dead-lettering, batching, publish and consume observers | Producer, Worker |

## Tracing

Every service sends its traces and metrics to OpenTelemetry (`Telemetry/SampleTelemetry.cs`, one call in each
`Program.cs`). `docker-compose.yml` starts Jaeger, which takes them over OTLP: open <http://localhost:16686>, pick a
service and look at a trace. A publish, the outbox, the broker, every consumer and retry, a routing slip or a state
machine show up as one trace across the services; see [docs/telemetry.md](../docs/telemetry.md). To send them
elsewhere set `OTEL_EXPORTER_OTLP_ENDPOINT`. `k8s/observability.yaml` runs an OpenTelemetry Collector and Jaeger in a
Kubernetes cluster instead (the commands to reach them are at the top of the file).

## Running one

```bash
docker compose -f samples/docker-compose.yml up -d     # RabbitMQ with the delayed-message plugin
dotnet run --project samples/PubSub/PubSub.Email       # one terminal per service
dotnet run --project samples/PubSub/PubSub.Analytics
dotnet run --project samples/PubSub/PubSub.Publisher
```

Every web service has Swagger UI at `/swagger` (its root redirects there) and a `.http` file next to its `Program.cs` with the requests to send, and logs what it does with
a `[ServiceName]` prefix. The broker is expected on `localhost:5672` with the default `guest` user and the `fxlink` virtual
host (`docker-compose.yml` creates it); its management UI is on <http://localhost:15672>.

The clusters that use a database (`StateMachine`, `OutboxInbox`, `JobConsumer`) use PostgreSQL, which the same
`docker-compose.yml` starts (`postgres` / `postgres` on `localhost:5432`). Each service creates its own database on
start and applies its EF Core migrations (`Migrations/` in the project); to point a service elsewhere set
`ConnectionStrings__Db`. After changing a model, add a migration from the repository root with
`dotnet ef migrations add <Name> --project samples/<Cluster>/<Service> --context <DbContext>`.
