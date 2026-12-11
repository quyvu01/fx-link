# FxLink.EntityFramework

Entity Framework Core persistence for FxLink: Outbox, Inbox, state machines and job consumers.

[**FxLink**](https://github.com/quyvu01/fx-link) · [**Full README**](https://github.com/quyvu01/fx-link/blob/master/README.md) · [**Samples**](https://github.com/quyvu01/fx-link/tree/master/samples)

---

Stores FxLink's state in your own database. The tables are ordinary EF Core tables: map them in your
`DbContext` and add a migration.

## Installation

```bash
dotnet add package FxLink
dotnet add package FxLink.EntityFramework
```

> **Warning**
>
> All FxLink.* packages must use the same version.

## Map the entities

```csharp
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddInboxRecordEntity();
        modelBuilder.AddStateMachineInstance<ReservationInstance>();   // one per saga
        modelBuilder.AddJobConsumerInstances();                        // if you use job consumers
    }
}
```

## Outbox and Inbox

The Outbox stores outgoing messages in the same transaction as your business data and sends them afterwards. The
Inbox records that a consumer handled a message, so a redelivery does not repeat its side effects.

```csharp
builder.Services.AddFxLink(opts =>
{
    opts.UseOutbox(outbox =>
    {
        outbox.EntityFrameworkOutbox(ef => ef.AddDbContext<AppDbContext>());
        outbox.DispatcherOptions(d => d.PollInterval = TimeSpan.FromSeconds(2));
    });
    opts.UseInbox(inbox => inbox.EntityFrameworkInbox(ef => ef.AddDbContext<AppDbContext>()));
});
```

## State machines

```csharp
opts.AddStateMachines(machines =>
{
    machines.Of<ReservationStateMachine>(cfg => cfg.EntityFrameworkRepository(ef =>
    {
        ef.DbContextFactory(sp => sp.GetRequiredService<AppDbContext>());
        ef.UseConcurrencyMode(mode => mode.Pessimistic(SqlDialect.PostgreSql));   // or Optimistic()
    }));
});
```

## Job consumers

```csharp
opts.AddJobConsumerStateMachines(jobs => jobs.ConcurrentJobLimit = 2)
    .EntityFrameworkRepository(ef =>
    {
        ef.SetIsolationLevel(IsolationLevel.ReadCommitted);
        ef.UseConcurrencyMode(mode => mode.Pessimistic(SqlDialect.PostgreSql));
        ef.DbContextFactory(sp => sp.GetRequiredService<AppDbContext>());
    });
```

## Related packages

| Package | Description |
|---|---|
| **Core** | |
| [FxLink](https://www.nuget.org/packages/FxLink) | Messages, consumers, request/response, retries, Outbox/Inbox, sagas, routing slips, job consumers |
| **Persistence** | |
| [FxLink.EntityFramework](https://www.nuget.org/packages/FxLink.EntityFramework) | EF Core stores for the Outbox/Inbox, state machines and job consumers (this package) |
| **Transports** | |
| [FxLink.RabbitMq](https://www.nuget.org/packages/FxLink.RabbitMq) | RabbitMQ transport |
| [FxLink.Aws.Sqs](https://www.nuget.org/packages/FxLink.Aws.Sqs) | Amazon SNS + SQS transport |
| [FxLink.Nats](https://www.nuget.org/packages/FxLink.Nats) | NATS JetStream transport |
| FxLink.Azure.ServiceBus | Azure Service Bus transport (not published on NuGet yet) |

## License

Apache-2.0.
