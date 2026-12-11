# FxLink

A distributed messaging framework for .NET: pub/sub, request/response, sagas, long-running jobs and reliable delivery, on the broker you already run.

[**FxLink**](https://github.com/quyvu01/fx-link) · [**Full README**](https://github.com/quyvu01/fx-link/blob/master/README.md) · [**Samples**](https://github.com/quyvu01/fx-link/tree/master/tests)

---

You write consumers and publish messages. FxLink handles serialization, routing, retries, dead-lettering and
delivery guarantees, and a small transport package binds it to RabbitMQ, Amazon SNS/SQS, Azure Service Bus or
NATS JetStream. An in-memory transport runs everything in one process, for tests.

## Features

- **Publish/subscribe** with fan-out: every consumer type gets its own copy of a message.
- **Request/response** (`IRequester<T>`) over any transport, with timeouts.
- **Consumer pipeline**: retries with backoff, dead-lettering, batching and your own behaviors.
- **Interface contracts**: publish anonymous objects against an interface, without sharing a class.
- **Transactional Outbox** and **idempotent Inbox** on top of at-least-once delivery.
- **State machines** (sagas) with correlation, schedules and request steps.
- **Job consumers** for long-running work, with concurrency limits, retries, cancel and checkpoints.
- **Routing slips** with automatic compensation.
- **Supervision**: a failed broker connector is restarted with backoff and an optional circuit breaker.
- Targets **.NET 8, 9 and 10**.

> **Warning**
>
> All FxLink.* packages must use the same version.

## Installation

```bash
dotnet add package FxLink
dotnet add package FxLink.RabbitMq          # or FxLink.Aws.Sqs / FxLink.Nats
dotnet add package FxLink.EntityFramework   # optional: Outbox, Inbox, sagas, job consumers
```

## Quick start

```csharp
public sealed class OrderPlaced
{
    public Guid OrderId { get; set; }
}

public sealed class OrderPlacedConsumer(ILogger<OrderPlacedConsumer> logger) : IConsumer<OrderPlaced>
{
    public Task ConsumeAsync(IConsumeContext<OrderPlaced> context, CancellationToken token = default)
    {
        logger.LogInformation("Order placed: {OrderId}", context.Message.OrderId);
        return Task.CompletedTask;
    }
}

// 1. Register FxLink and a transport (opts.UseInMemory() needs no broker)
builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "/"));
});

// 2. Publish from anywhere
app.MapPost("/orders", async (IPublisher publisher) =>
{
    await publisher.PublishAsync(new OrderPlaced { OrderId = Guid.NewGuid() });
    return Results.Accepted();
});
```

## Request/response

```csharp
public sealed class StockConsumer : IConsumer<CheckStock>
{
    public Task ConsumeAsync(IConsumeContext<CheckStock> context, CancellationToken token = default) =>
        context.ResponseAsync(new StockLevel { Sku = context.Message.Sku, Quantity = 12 }, token);
}

// caller, with IRequester<CheckStock>
var reply = await requester.RequestAsync<StockLevel>(new CheckStock { Sku = "abc" }, token);
Console.WriteLine(reply.Message.Quantity);
```

## Retries and dead-lettering

A consumer that throws is retried with backoff (2s, 4s, 8s by default), then the message is dead-lettered.
A consumer definition changes that (register definitions with `AddConsumerDefinitionsFromAssemblies`):

```csharp
public sealed class OrderPlacedDefinition : ConsumerDefinition<OrderPlacedConsumer>
{
    public override void Configure(IConsumerConfigurator<OrderPlacedConsumer> options) =>
        options.UseMessageRetry(retry =>
        {
            retry.Intervals(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));
            retry.Ignore<InvalidDataException>();   // straight to the dead-letter, no retries
        });
}
```

## Batching, interface contracts and message names

```csharp
// Consume in groups
public sealed class InventoryBatchDefinition : ConsumerDefinition<InventoryBatchConsumer>  // IConsumer<IBatch<IInventoryCreated>>
{
    public override void Configure(IConsumerConfigurator<InventoryBatchConsumer> options) =>
        options.UseBatching<IInventoryCreated>(batch => batch
            .GroupBy(x => x.Message.Name)
            .SetMessageLimit(3)
            .SetTimeLimit(TimeSpan.FromSeconds(5)));
}

// Publish against an interface
await publisher.PublishAsync<IOrderCreated>(new { OrderId = id, Price = 10m }, token);

// Choose the name used on the broker (register with AddMessageDefinitionsFromAssemblies)
public sealed class CalendarCreatedDefinition : MessageDefinition<ICalendarCreated>
{
    public override void Configure(IMessageConfigurator<ICalendarCreated> options) =>
        options.Name("calendar.created");
}
```

## Job consumers

For work that takes minutes or hours. The job runs in the background instead of holding the message, and state
machines track it: concurrency limits per instance, retries, timeouts, cancel, progress and checkpoints.

Job consumers need `FxLink.EntityFramework` for their state and a delay scheduler on the transport.

```csharp
public sealed class ConvertVideoConsumer : IJobConsumer<IConvertVideo>
{
    public async Task RunAsync(IJobConsumeContext<IConvertVideo> context)
    {
        context.TryGetJobState<Checkpoint>(out var checkpoint);       // resume after a retry
        for (var part = checkpoint?.Part ?? 0; part < 10; part++)
        {
            await Task.Delay(1000, context.CancellationToken);        // always pass the token
            await context.SetJobProgressAsync(part + 1, 10);
            await context.SaveJobStateAsync(new Checkpoint { Part = part + 1 });
        }
    }
}

builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddJobConsumerStateMachines(jobs =>
        {
            jobs.ConcurrentJobLimit = 2;
            jobs.JobTimeout = TimeSpan.FromMinutes(30);
        })
        .EntityFrameworkRepository(ef =>
        {
            ef.SetIsolationLevel(IsolationLevel.ReadCommitted);
            ef.UseConcurrencyMode(mode => mode.Pessimistic(SqlDialect.PostgreSql));
            ef.DbContextFactory(sp => sp.GetRequiredService<AppDbContext>());
        });
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "/"));
    opts.UseRabbitMqDelayScheduler();
});

// in your DbContext's OnModelCreating, then add a migration
modelBuilder.AddJobConsumerInstances();

// submit, cancel, run again
await publisher.SubmitJobAsync<IConvertVideo>(jobId, new { Path = "movie.mov" }, token);
await publisher.CancelJobAsync(jobId, "user", token);
await publisher.RetryJobAsync(jobId, token);
```

A failed job is retried according to the job consumer's `ConsumerDefinition`; without one it is not retried.
Consume `IJobStarted<TJob>`, `IJobCompleted<TJob>` or `Fault<TJob>` to react to a job
(`IJobCompleted<TJob>` is in `FxLink.Implementations.JobService.JobStateMachines.Events`, `Fault<T>` in
`FxLink.Faults`). A job can run more than once, for example when an instance loses its connection, so make its
side effects idempotent.

## Sagas and routing slips

```csharp
public sealed class ReservationStateMachine : StateMachine<ReservationInstance>
{
    public IState Reserved { get; private set; }
    public IEvent<ReserveInventory> ReserveInventoryEvent { get; private set; }
    public IEvent<ReleaseInventory> ReleaseInventoryEvent { get; private set; }

    public ReservationStateMachine()
    {
        Event(ReserveInventoryEvent, e => e.CorrelationId(x => x.Message.OrderId));
        Event(ReleaseInventoryEvent, e => e.CorrelationId(x => x.Message.OrderId));

        Initially(When(ReserveInventoryEvent)
            .Then(ctx => ctx.Instance.OrderId = ctx.Message.OrderId)
            .TransitionTo(Reserved));

        During(Reserved, When(ReleaseInventoryEvent)
            .Publish(ctx => new InventoryReleased { OrderId = ctx.Instance.OrderId })
            .Complete());
    }
}

// routing slip: activities run in order and are compensated in reverse if one fails
opts.AddRoutingSlip(slip => slip.AddActivity<ReserveInventoryActivity>());
await executor.RunAsync(cfg => cfg.AddArgument(new ReserveInventoryArgs { Quantity = 1 }), token);
```

Saga persistence is in [FxLink.EntityFramework](https://www.nuget.org/packages/FxLink.EntityFramework).

## Related packages

| Package | Description |
|---|---|
| **Core** | |
| [FxLink](https://www.nuget.org/packages/FxLink) | Messages, consumers, request/response, retries, Outbox/Inbox, sagas, routing slips, job consumers (this package) |
| **Persistence** | |
| [FxLink.EntityFramework](https://www.nuget.org/packages/FxLink.EntityFramework) | EF Core stores for the Outbox/Inbox, state machines and job consumers |
| **Transports** | |
| [FxLink.RabbitMq](https://www.nuget.org/packages/FxLink.RabbitMq) | RabbitMQ transport |
| [FxLink.Aws.Sqs](https://www.nuget.org/packages/FxLink.Aws.Sqs) | Amazon SNS + SQS transport |
| [FxLink.Nats](https://www.nuget.org/packages/FxLink.Nats) | NATS JetStream transport |
| FxLink.Azure.ServiceBus | Azure Service Bus transport (not published on NuGet yet) |

## License

Apache-2.0.
