# FxLink.Aws.Sqs

Amazon SNS + SQS transport for FxLink.

[**FxLink**](https://github.com/quyvu01/fx-link) · [**Full README**](https://github.com/quyvu01/fx-link/blob/master/README.md) · [**Samples**](https://github.com/quyvu01/fx-link/tree/master/samples)

---

Publishing goes to an SNS topic; each consumer reads its own SQS queue subscribed to the topics it consumes.

## Installation

```bash
dotnet add package FxLink
dotnet add package FxLink.Aws.Sqs
```

> **Warning**
>
> All FxLink.* packages must use the same version.

## Usage

```csharp
builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddSqs(sqs =>
    {
        sqs.Region(RegionEndpoint.USEast1, credential =>
        {
            // Omit these for the default AWS credential chain. ServiceUrl targets LocalStack.
            credential.ServiceUrl("http://localhost:4566");
            credential.AccessKeyId("test");
            credential.SecretAccessKey("test");
        });
        sqs.MaxReceiveCount(5);
    });
    opts.UseSqsDelayScheduler();   // delayed publish and job consumers
});
```

## How it works

- Topics, queues, subscriptions, access policies and dead-letter queues are created at startup. A publisher
  creates the topic of a message nobody consumes yet.
- **Retry backoff is not implemented for consumers yet**: a consumer that throws is redelivered by SQS and moved
  to the dead-letter queue after `MaxReceiveCount` deliveries.
- Delays are limited to 15 minutes, which also limits job retry intervals.
- Job consumers give each instance its own queue, deleted on shutdown. A crashed instance leaves it behind.

## Related packages

| Package | Description |
|---|---|
| **Core** | |
| [FxLink](https://www.nuget.org/packages/FxLink) | Messages, consumers, request/response, retries, Outbox/Inbox, sagas, routing slips, job consumers |
| **Persistence** | |
| [FxLink.EntityFramework](https://www.nuget.org/packages/FxLink.EntityFramework) | EF Core stores for the Outbox/Inbox, state machines and job consumers |
| **Transports** | |
| [FxLink.RabbitMq](https://www.nuget.org/packages/FxLink.RabbitMq) | RabbitMQ transport |
| [FxLink.Aws.Sqs](https://www.nuget.org/packages/FxLink.Aws.Sqs) | Amazon SNS + SQS transport (this package) |
| [FxLink.Nats](https://www.nuget.org/packages/FxLink.Nats) | NATS JetStream transport |
| FxLink.Azure.ServiceBus | Azure Service Bus transport (not published on NuGet yet) |

## License

Apache-2.0.
