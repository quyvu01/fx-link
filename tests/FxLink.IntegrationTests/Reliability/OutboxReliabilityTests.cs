using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.EntityFramework.Extensions;
using FxLink.Extensions;
using FxLink.IntegrationTests.Support;
using FxLink.Registries;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Reliability;

// What the outbox promises, proven on real RabbitMQ and PostgreSQL:
//   1. a message is sent if, and only if, the transaction that published it commits;
//   2. every committed message is sent exactly once, however many are waiting at the same time;
//   3. the messages one handler publishes arrive in the order it published them.
[Trait("Broker", "RabbitMq")]
[Trait("Database", "Postgres")]
[Trait("Guarantee", "Outbox")]
public class OutboxReliabilityTests
{
    public sealed class ShopOrder
    {
        public Guid Id { get; set; }
    }

    public sealed class ShopDbContext(DbContextOptions<ShopDbContext> options) : DbContext(options)
    {
        public DbSet<ShopOrder> Orders { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddOutboxMessageEntity();
            base.OnModelCreating(modelBuilder);
        }
    }

    public sealed class OutboxOrderPlaced
    {
        public Guid OrderId { get; set; }
    }

    public sealed class OutboxSequenceTrigger
    {
        public int Count { get; set; }
    }

    public sealed class OutboxSequenced
    {
        public int Number { get; set; }
    }

    public sealed class Received
    {
        public ConcurrentQueue<Guid> Orders { get; } = new();
        public ConcurrentQueue<int> Numbers { get; } = new();
    }

    public sealed class OrderPlacedCollector(Received received) : IConsumer<OutboxOrderPlaced>
    {
        public Task ConsumeAsync(IConsumeContext<OutboxOrderPlaced> context, CancellationToken token = default)
        {
            received.Orders.Enqueue(context.Message.OrderId);
            return Task.CompletedTask;
        }
    }

    // Publishes a run of messages from inside a handler, so they share one correlation id (and so one outbox partition).
    public sealed class SequenceTriggerConsumer(ShopDbContext db) : IConsumer<OutboxSequenceTrigger>
    {
        public async Task ConsumeAsync(IConsumeContext<OutboxSequenceTrigger> context, CancellationToken token = default)
        {
            foreach (var number in Enumerable.Range(1, context.Message.Count))
                await context.PublishAsync(new OutboxSequenced { Number = number }, token);
            await db.SaveChangesAsync(token);
        }
    }

    public sealed class SequencedCollector(Received received) : IConsumer<OutboxSequenced>
    {
        public Task ConsumeAsync(IConsumeContext<OutboxSequenced> context, CancellationToken token = default)
        {
            received.Numbers.Enqueue(context.Message.Number);
            return Task.CompletedTask;
        }
    }

    private static Task<ReliabilityHost> StartAsync(Received received, bool oneAtATime = false) => ReliabilityHost.StartAsync(
        (services, connectionString) =>
        {
            services.AddSingleton(received);
            services.AddDbContext<ShopDbContext>(o => o.UseNpgsql(connectionString));
        },
        opts =>
        {
            opts.AddConsumer<OrderPlacedCollector>();
            opts.AddConsumer<SequenceTriggerConsumer>();
            opts.AddConsumer<SequencedCollector>();
            opts.UseOutbox(outbox =>
            {
                outbox.EntityFrameworkOutbox(ef => ef.AddDbContext<ShopDbContext>());
                outbox.DispatcherOptions(d => d.PollInterval = TimeSpan.FromMilliseconds(200));
            });
        },
        async services =>
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ShopDbContext>().Database.EnsureCreatedAsync();
        },
        // A consumer handles up to 16 messages at once by default, which reorders what it sees; ordering is only
        // observable at a consumer that takes one message at a time.
        c =>
        {
            if (!oneAtATime) return;
            c.PrefetchCount(1);
            c.ConcurrentMessageLimit(1);
        });

    private static async Task PlaceOrderAsync(ReliabilityHost host, Guid orderId, bool commit)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDbContext>();
        db.Orders.Add(new ShopOrder { Id = orderId });
        await scope.ServiceProvider.GetRequiredService<IPublisher>()
            .PublishAsync(new OutboxOrderPlaced { OrderId = orderId });

        // Not committing stands for the process dying between "publish" and "commit".
        if (commit) await db.SaveChangesAsync();
    }

    private static async Task<int> CountAsync<T>(ReliabilityHost host) where T : class
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopDbContext>().Set<T>().CountAsync();
    }

    [Fact]
    public async Task A_message_is_sent_only_when_the_transaction_that_published_it_commits()
    {
        var received = new Received();
        await using var host = await StartAsync(received);
        var lost = Guid.NewGuid();
        var kept = Guid.NewGuid();

        await PlaceOrderAsync(host, lost, commit: false);
        await PlaceOrderAsync(host, kept, commit: true);

        await Polling.WaitUntilAsync(() => received.Orders.Contains(kept), TimeSpan.FromSeconds(20));
        await Task.Delay(TimeSpan.FromSeconds(1)); // time for a wrongly stored message to be sent as well
        received.Orders.ShouldNotContain(lost);
        (await CountAsync<ShopOrder>(host)).ShouldBe(1);
        await Polling.WaitUntilAsync(() => CountAsync<OutboxMessage>(host).GetAwaiter().GetResult() == 0,
            TimeSpan.FromSeconds(10));
        host.Errors.Entries.ShouldBeEmpty();
    }

    // Regression: the dispatcher used to share one DbContext between the partitions it sent at the same time, which
    // failed with "A second operation was started on this context" and sent messages again.
    [Fact]
    public async Task Every_committed_message_is_sent_exactly_once_when_many_are_waiting_at_the_same_time()
    {
        const int count = 40;
        var received = new Received();
        await using var host = await StartAsync(received);

        var orders = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToList();
        await Task.WhenAll(orders.Select(id => PlaceOrderAsync(host, id, commit: true)));

        await Polling.WaitUntilAsync(() => received.Orders.Count >= count, TimeSpan.FromSeconds(30));
        await Task.Delay(TimeSpan.FromSeconds(2)); // a duplicate would arrive about now
        received.Orders.OrderBy(x => x).ShouldBe(orders.OrderBy(x => x));
        (await CountAsync<OutboxMessage>(host)).ShouldBe(0);
        host.Errors.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_messages_one_handler_publishes_arrive_in_the_order_it_published_them()
    {
        const int count = 30;
        var received = new Received();
        await using var host = await StartAsync(received, oneAtATime: true);

        await host.Services.GetRequiredService<IPublisher>().PublishAsync(new OutboxSequenceTrigger { Count = 0 });
        await Task.Delay(TimeSpan.FromSeconds(1));
        // The trigger above is a no-op that makes sure the handler's queue exists before the real one is sent.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IPublisher>()
                .PublishAsync(new OutboxSequenceTrigger { Count = count });
            await scope.ServiceProvider.GetRequiredService<ShopDbContext>().SaveChangesAsync();
        }

        await Polling.WaitUntilAsync(() => received.Numbers.Count >= count, TimeSpan.FromSeconds(30));
        received.Numbers.ToArray().ShouldBe(Enumerable.Range(1, count).ToArray());
        host.Errors.Entries.ShouldBeEmpty();
    }
}
