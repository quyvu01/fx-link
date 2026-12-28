# Tracing and metrics

FxLink makes activities (`System.Diagnostics.Activity`) and metrics (`System.Diagnostics.Metrics`) and sends them nowhere
itself: whatever listens to them does. With OpenTelemetry:

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource("FxLink").AddOtlpExporter())
    .WithMetrics(m => m.AddMeter("FxLink").AddOtlpExporter());
```

The names are also `FxLinkTelemetry.SourceName` and `FxLinkTelemetry.MeterName`. With no listener nothing is recorded; a
message still carries the trace context of the current activity, so a service that does listen further on is not cut off.

## What a trace looks like

```
POST /orders                                  (your span)
└─ OrderCreated enqueue          producer     stored in the outbox
   └─ outbox dispatch            internal     the dispatcher, minutes later if the broker was down
      └─ OrderCreated publish    producer     sent to the broker
         └─ OrderCreated process consumer     the consumer
            ├─ inbox claim       client       EF Core
            ├─ ShipOrder publish producer     what the consumer publishes goes on in the same trace
            └─ inbox mark_processed
```

Without the outbox the first two spans are one `OrderCreated publish`. A retry is a new `process` span whose parent is
the `publish` span of the retry, which is a child of the span that failed, so the attempts of one message stand in a row
in one trace.

| Span | Kind | Name |
|---|---|---|
| publish | producer | `{destination} publish`, `{type} publish` until the transport says where; `{type} enqueue` when stored in the outbox |
| consume | consumer | `{destination} process` |
| request | client | `{type} request` |
| outbox dispatch | internal | `outbox dispatch` |
| routing slip | internal | `{activity} execute`, `{activity} compensate` |
| state machine | internal | `{machine} {event}` |
| database (EF Core) | client | `{store} {operation}` |

A batch consumer gets one `process` span with a link to the trace of every message in the batch (`fxlink.batch.size`).

The spans of the database are made only inside a trace that already runs: the dispatcher polls the outbox all the time, and
each poll would otherwise be a trace of its own.

## Tags

| Tag | |
|---|---|
| `messaging.system` | `inmemory`, `rabbitmq`, `nats`, `aws_sqs`, `servicebus` |
| `messaging.destination.name` | the exchange (RabbitMQ), subject (NATS), topic (SQS, Service Bus) |
| `messaging.operation.name` | `publish`, `process`, `request` |
| `messaging.message.id`, `messaging.message.conversation_id` | |
| `fxlink.message.type` | the message type |
| `fxlink.consumer` | the consumer that handled it |
| `fxlink.delivery.kind`, `fxlink.retry.count` | a retry, and which one |
| `fxlink.consume.outcome` | `success`, `retry`, `dead_letter`, `duplicate`, `failure` |
| `fxlink.outbox.enqueued`, `fxlink.outbox.id` | on the span that stored a message |
| `fxlink.outbox.attempt`, `fxlink.outbox.age_ms`, `fxlink.outbox.result` | on `outbox dispatch`; the result is `dispatched`, `failed`, `dead_lettered` or `broker_unavailable` |
| `fxlink.routing_slip.*`, `fxlink.state_machine.*` | tracking number, activity, result; machine, event, instance, states |
| `db.system.name`, `db.operation.name`, `fxlink.store` | on the database spans |

## The outbox

The outbox keeps the headers of a message with it, `traceparent` among them, so nothing is added to the tables. The
dispatcher reads them back, starts `outbox dispatch` as a child of the span that stored the message, and sends with that
span current, so the consumer's span continues the same trace. `outbox dispatch` has the attempt, the age of the message
and the result; a message that fails to send is tried again later and each attempt is a span of the same trace.

## Metrics

| Instrument | Unit | |
|---|---|---|
| `messaging.client.sent.messages` | count | messages sent, by system, destination, type and `error.type` |
| `messaging.client.consumed.messages` | count | messages consumed, by system, destination, type and outcome |
| `messaging.publish.duration` | s | the time to publish |
| `messaging.process.duration` | s | the time a consumer took, with the pipeline |
| `fxlink.outbox.dispatched` | count | outbox messages dispatched, by result |
| `fxlink.outbox.dispatch.duration` | s | the time to dispatch one |
