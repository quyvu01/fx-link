# FxLink.RabbitMq

RabbitMQ transport for FxLink.

[**FxLink**](https://github.com/quyvu01/fx-link) · [**Full README**](https://github.com/quyvu01/fx-link/blob/master/README.md) · [**Samples**](https://github.com/quyvu01/fx-link/tree/master/samples)

---

Binds FxLink's consumers, publisher and requester to RabbitMQ.

## Installation

```bash
dotnet add package FxLink
dotnet add package FxLink.RabbitMq
```

> **Warning**
>
> All FxLink.* packages must use the same version.

## Usage

```csharp
builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);

    // Local development
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "/"));

    // Or with credentials and tuning
    opts.AddRabbitMq(rabbit =>
    {
        rabbit.Host("rabbit.internal", "/", 5672, credential =>
        {
            credential.UserName("user");
            credential.Password("password");
        });
        rabbit.PrefetchCount(16);
        rabbit.ConcurrentMessageLimit(8);
        rabbit.RequeueOnFailure(TimeSpan.FromSeconds(5));
    });

    opts.UseRabbitMqDelayScheduler();   // delayed publish and job consumers
});
```

## How it works

- One fanout exchange per message type and one queue per consumer type. A publisher declares the exchange, so
  publishing a message nobody consumes is not an error.
- Topology is **durable** by default and publisher confirms are on. With `Durable(false)` a receive endpoint also
  has to be auto-delete, because RabbitMQ 4 refuses a queue that is neither durable nor exclusive.
- Retries wait in a TTL queue; messages that run out of retries go to a dead-letter queue.
- Delayed publish needs the `rabbitmq_delayed_message_exchange` plugin.
- The message type travels in the `x-message-type` header.

## Related packages

| Package | Description |
|---|---|
| **Core** | |
| [FxLink](https://www.nuget.org/packages/FxLink) | Messages, consumers, request/response, retries, Outbox/Inbox, sagas, routing slips, job consumers |
| **Persistence** | |
| [FxLink.EntityFramework](https://www.nuget.org/packages/FxLink.EntityFramework) | EF Core stores for the Outbox/Inbox, state machines and job consumers |
| **Transports** | |
| [FxLink.RabbitMq](https://www.nuget.org/packages/FxLink.RabbitMq) | RabbitMQ transport (this package) |
| [FxLink.Aws.Sqs](https://www.nuget.org/packages/FxLink.Aws.Sqs) | Amazon SNS + SQS transport |
| [FxLink.Nats](https://www.nuget.org/packages/FxLink.Nats) | NATS JetStream transport |
| FxLink.Azure.ServiceBus | Azure Service Bus transport (not published on NuGet yet) |

## License

Apache-2.0.
