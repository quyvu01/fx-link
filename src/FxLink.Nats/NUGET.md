# FxLink.Nats

NATS JetStream transport for FxLink.

[**FxLink**](https://github.com/quyvu01/fx-link) · [**Full README**](https://github.com/quyvu01/fx-link/blob/master/README.md) · [**Samples**](https://github.com/quyvu01/fx-link/tree/master/samples)

---

Needs a server with JetStream enabled (`nats-server -js`); retries and delays need server 2.12 or newer.

## Installation

```bash
dotnet add package FxLink
dotnet add package FxLink.Nats
```

> **Warning**
>
> All FxLink.* packages must use the same version.

## Usage

```csharp
builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddNats(nats =>
    {
        nats.Server("nats://localhost:4222");
        nats.StreamName("FXLINK");      // one shared stream...
        nats.SubjectPrefix("fxlink");   // ...capturing "fxlink.>"
        nats.MaxDeliver(5);
        nats.AckWait(TimeSpan.FromSeconds(30));
        nats.MaxAckPending(100);
        nats.MaxAge(TimeSpan.FromDays(7));
    });
    opts.UseNatsDelayScheduler();       // delayed publish and job consumers
});
```

## How it works

- One subject per message type and one durable consumer per consumer type.
- A publish completes only after the server has stored the message.
- Messages that exhaust `MaxDeliver` stop being delivered.
- With `AutoProvision(false)` the stream and consumers are yours to manage, and job consumers work with a single
  instance only.

## Related packages

| Package | Description |
|---|---|
| **Core** | |
| [FxLink](https://www.nuget.org/packages/FxLink) | Messages, consumers, request/response, retries, Outbox/Inbox, sagas, routing slips, job consumers |
| **Persistence** | |
| [FxLink.EntityFramework](https://www.nuget.org/packages/FxLink.EntityFramework) | EF Core stores for the Outbox/Inbox, state machines and job consumers |
| **Transports** | |
| [FxLink.RabbitMq](https://www.nuget.org/packages/FxLink.RabbitMq) | RabbitMQ transport |
| [FxLink.Aws.Sqs](https://www.nuget.org/packages/FxLink.Aws.Sqs) | Amazon SNS + SQS transport |
| [FxLink.Nats](https://www.nuget.org/packages/FxLink.Nats) | NATS JetStream transport (this package) |
| FxLink.Azure.ServiceBus | Azure Service Bus transport (not published on NuGet yet) |

## License

Apache-2.0.
