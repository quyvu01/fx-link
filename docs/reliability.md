# Reliability

What FxLink does when something goes wrong, and what each transport adds. The names are those of the options in code;
the defaults are in the XML comments next to them.

## A message that fails

1. **Retry.** `RetryPipelineBehavior` retries a failed handler in the process and then republishes the message to the
   retry path of the transport (a retry exchange and queue on RabbitMQ, a scheduled message on NATS, a message put back on the topic after the backoff on Service Bus).
2. **Dead letter.** When the retries are used up the message is parked in the dead-letter topology with why it failed:
   `x-fault-type`, `x-fault-message` and `x-fault-stacktrace`, as headers, properties or attributes of the broker.
3. **Last resort of the transport.** When the retry machinery itself fails (the republish, the inbox), what happens is
   the transport's own:

| Transport | Dead-letter queue | A delivery that fails outside the retry |
| --- | --- | --- |
| RabbitMQ | `{exchange}.deadletter` exchange and queue, declared by the first dead letter | acknowledged and logged, so it is lost; with `RequeueOnFailure(delay)` it is requeued after the delay |
| NATS JetStream | durable consumer `{consumer}-deadletter`, made before every dead letter | acknowledged and logged, so it is lost; with `RequeueOnFailure(delay)` it is nak'd and JetStream redelivers it after the delay |
| SQS | `{queue}-deadletter`, made by the first message moved to it | deleted and logged, so it is lost; with `RequeueOnFailure(delay)` it is left on the queue and made visible after the delay, and a message received more than `MaxReceiveCount` times is moved |
| Azure Service Bus | the dead-letter sub-queue of every subscription | abandoned with the fault as properties, so the broker's `MaxDeliveryCount` dead-letters it; a delivery whose lock is gone is left alone |

Retry and dead-letter topology is declared when it is first needed, not when a consumer starts, so a message that is never
retried costs the broker nothing for it.

## A handler that runs long

- **SQS:** the visibility of the message is extended while the handler runs (every 70% of the visibility timeout of the
  queue, up to 12 hours), so no other reader receives it. `MaxConcurrentMessages(n)` limits how many messages a queue's
  consumer handles at once; the queue is only asked for as many as there are free places, and the rest stay visible to
  the other instances.
- **Azure Service Bus:** the lock is renewed by the SDK for up to `MaxAutoLockRenewalDuration`.

## The broker is unreachable

- Every transport reports what it learns to `IBrokerConnectionMonitor` (`Unknown`, `Connected`, `Disconnected`). A send
  that fails for lack of a broker is raised as `BrokerUnavailableException`.
- **Outbox.** A send that failed because of the broker does not count as an attempt at the message. While the monitor says
  `Disconnected` the dispatcher probes with one partition per tick and sends everything again when it goes through. A
  message that keeps failing on its own is dead-lettered after `MaxAttemptsBeforeDeadLetter` (5).
- **Supervisor.** `ServerSupervisor` restarts a connector that faulted. After `CircuitBreakerThreshold` (3) consecutive
  failures the circuit opens for `CircuitBreakerResetTime` (1 minute) before it tries again.
- **RabbitMQ publish channels.** A channel found closed is replaced before it is used; one that cannot be replaced stays
  in the pool, so an outage does not drain it. RabbitMQ and NATS also use their client's own reconnection, and RabbitMQ
  declares again what it declared when the connection is back.

## How it is tested

The integration tests start the brokers themselves (Testcontainers: RabbitMQ, NATS, LocalStack for SQS, the Azure
Service Bus emulator) and cover retry and dead letters, failures, outages (through a proxy that cuts the connection), and
two instances reading one queue. See `tests/FxLink.IntegrationTests/Reliability`.
