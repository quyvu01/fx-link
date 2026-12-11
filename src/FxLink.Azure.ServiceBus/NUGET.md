# FxLink.Azure.ServiceBus

Azure Service Bus transport for FxLink.

[**FxLink**](https://github.com/quyvu01/fx-link) · [**Full README**](https://github.com/quyvu01/fx-link/blob/master/README.md) · [**Samples**](https://github.com/quyvu01/fx-link/tree/master/samples)

---

> **Status: not verified against a real broker.** The unit tests pass, but publish/consume, retry, dead-letter,
> delay and request/response have not been exercised against Azure Service Bus or its emulator.

## Installation

```bash
dotnet add package FxLink
dotnet add package FxLink.Azure.ServiceBus
```

> **Warning**
>
> All FxLink.* packages must use the same version.

## Usage

```csharp
builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddServiceBus(bus =>
    {
        bus.Namespace("my-namespace.servicebus.windows.net");   // or bus.ConnectionString("Endpoint=sb://...")
        bus.MaxDeliveryCount(5);
        bus.LockDuration(TimeSpan.FromSeconds(30));
        bus.MaxConcurrentCalls(8);
    });
    opts.UseServiceBusDelayScheduler();   // delayed publish and job consumers
});
```

## How it works

- One topic per message type and one subscription per consumer type. A retry reaches only the consumer that failed.
- Request/response uses one session-enabled reply queue.
- With `AutoProvision` on, entities are created at run time, including a publisher's topic, which needs Manage
  rights. With `AutoProvision(false)`, create them yourself (`IServiceBusTopologyExporter` describes them); job
  consumers then work with a single instance only.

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
| [FxLink.Nats](https://www.nuget.org/packages/FxLink.Nats) | NATS JetStream transport |
| FxLink.Azure.ServiceBus | Azure Service Bus transport (not published on NuGet yet) (this package) |

## License

Apache-2.0.
