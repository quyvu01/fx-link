using System.Collections.Concurrent;
using System.Diagnostics;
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

// How much the library carries on real RabbitMQ and PostgreSQL, and how long a message takes. Each test checks that
// nothing is lost or duplicated at that volume, then writes its numbers and the machine's description with LoadReport.
//
// The assertions on speed are only floors far below what a laptop does: they catch a collapse (a lock held across a
// network call, a polling loop that stopped polling), not a few percent. The numbers worth reading are in the report.
[Trait("Broker", "RabbitMq")]
[Trait("Database", "Postgres")]
[Trait("Category", "Load")]
public class LoadTests
{
    public sealed class LoadOrder
    {
        public int Number { get; set; }
        public long SentAt { get; set; } // Stopwatch timestamp: the publisher and the consumer share a process
    }

    // Tells a handler to publish a run of messages, so they share the handler's correlation id and so one partition.
    public sealed class LoadFanOut
    {
        public int First { get; set; }
        public int Count { get; set; }
    }

    public sealed class LoadFanOutConsumer(LoadDbContext db) : IConsumer<LoadFanOut>
    {
        public async Task ConsumeAsync(IConsumeContext<LoadFanOut> context, CancellationToken token = default)
        {
            for (var i = 0; i < context.Message.Count; i++)
                await context.PublishAsync(
                    new LoadOrder { Number = context.Message.First + i, SentAt = Stopwatch.GetTimestamp() }, token);
            await db.SaveChangesAsync(token);
        }
    }

    public sealed class LoadDbContext(DbContextOptions<LoadDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddOutboxMessageEntity();
            base.OnModelCreating(modelBuilder);
        }
    }

    public sealed class LoadSink
    {
        public ConcurrentQueue<(int Number, double LatencyMs)> Received { get; } = new();
    }

    public sealed class LoadOrderConsumer(LoadSink sink) : IConsumer<LoadOrder>
    {
        public Task ConsumeAsync(IConsumeContext<LoadOrder> context, CancellationToken token = default)
        {
            sink.Received.Enqueue((context.Message.Number,
                Stopwatch.GetElapsedTime(context.Message.SentAt).TotalMilliseconds));
            return Task.CompletedTask;
        }
    }

    private static Task<ReliabilityHost> StartAsync(LoadSink sink, bool outbox, ReliabilityEnvironment environment = null,
        bool consumer = true) => ReliabilityHost.StartAsync(
        (services, connectionString) =>
        {
            services.AddSingleton(sink);
            services.AddDbContext<LoadDbContext>(o => o.UseNpgsql(connectionString));
        },
        opts =>
        {
            if (consumer) opts.AddConsumer<LoadOrderConsumer>();
            if (consumer) opts.AddConsumer<LoadFanOutConsumer>();
            if (outbox)
                opts.UseOutbox(o =>
                {
                    o.EntityFrameworkOutbox(ef => ef.AddDbContext<LoadDbContext>());
                    o.DispatcherOptions(d =>
                    {
                        d.PollInterval = TimeSpan.FromMilliseconds(50);
                        if (int.TryParse(Environment.GetEnvironmentVariable("FXLINK_LOAD_PARTITIONS"), out var partitions))
                            d.MaxPartitionsPerTick = partitions;
                    });
                });
        },
        async services =>
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<LoadDbContext>().Database.EnsureCreatedAsync();
        },
        environment: environment);

    private static async Task<int> RowsLeftAsync(ReliabilityHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LoadDbContext>().Set<OutboxMessage>().CountAsync();
    }

    private static double Rate(int count, TimeSpan elapsed) => Math.Round(count / elapsed.TotalSeconds, 1);

    [Fact]
    public async Task Publishing_directly_carries_twenty_thousand_messages_with_none_lost_or_duplicated()
    {
        const int count = 20_000;
        const int parallelism = 32;
        var sink = new LoadSink();
        await using var host = await StartAsync(sink, outbox: false);
        await host.QueueOfAsync(typeof(LoadOrderConsumer));
        var publisher = host.Services.GetRequiredService<IPublisher>();

        var clock = Stopwatch.StartNew();
        await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = parallelism },
            async (i, token) => await publisher.PublishAsync(
                new LoadOrder { Number = i, SentAt = Stopwatch.GetTimestamp() }, token));
        var published = clock.Elapsed;
        await Polling.WaitUntilAsync(() => sink.Received.Count >= count, TimeSpan.FromSeconds(120), pollMs: 100);
        var total = clock.Elapsed;

        var latencies = sink.Received.Select(r => r.LatencyMs).ToList();
        await LoadReport.WriteAsync("publish-direct",
            new Dictionary<string, object> { ["messages"] = count, ["publishers"] = parallelism, ["consumerConcurrency"] = "default" },
            new Dictionary<string, object>
            {
                ["publishPerSecond"] = Rate(count, published),
                ["endToEndPerSecond"] = Rate(count, total),
                ["latencyMsP50"] = Math.Round(LoadReport.Percentile(latencies, 0.50), 1),
                ["latencyMsP95"] = Math.Round(LoadReport.Percentile(latencies, 0.95), 1),
                ["latencyMsP99"] = Math.Round(LoadReport.Percentile(latencies, 0.99), 1),
                ["latencyMsMax"] = Math.Round(latencies.Max(), 1)
            });

        sink.Received.Count.ShouldBe(count);
        sink.Received.Select(r => r.Number).Distinct().Count().ShouldBe(count);
        Rate(count, total).ShouldBeGreaterThan(200); // a floor, not a target
        host.Errors.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_outbox_carries_two_thousand_committed_orders_each_in_a_partition_of_its_own_with_none_lost_or_duplicated()
    {
        const int count = 2_000;
        const int parallelism = 16;
        var sink = new LoadSink();
        await using var host = await StartAsync(sink, outbox: true);
        await host.QueueOfAsync(typeof(LoadOrderConsumer));

        // Every order is its own transaction and its own partition, which is how a web application uses the outbox.
        var clock = Stopwatch.StartNew();
        await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = parallelism },
            async (i, token) =>
            {
                await using var scope = host.Services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IPublisher>()
                    .PublishAsync(new LoadOrder { Number = i, SentAt = Stopwatch.GetTimestamp() }, token);
                await scope.ServiceProvider.GetRequiredService<LoadDbContext>().SaveChangesAsync(token);
            });
        var committed = clock.Elapsed;
        await Polling.WaitUntilAsync(() => sink.Received.Count >= count, TimeSpan.FromSeconds(180), pollMs: 100);
        var total = clock.Elapsed;

        // A row is removed after its message is sent, so the last ones can outlive the last delivery by a moment.
        await Polling.WaitUntilAsync(() => RowsLeftAsync(host).GetAwaiter().GetResult() == 0, TimeSpan.FromSeconds(30));
        var left = await RowsLeftAsync(host);

        var latencies = sink.Received.Select(r => r.LatencyMs).ToList();
        await LoadReport.WriteAsync("outbox",
            new Dictionary<string, object>
            {
                ["messages"] = count, ["committers"] = parallelism, ["pollIntervalMs"] = 50, ["maxPartitionsPerTick"] = 20
            },
            new Dictionary<string, object>
            {
                ["commitPerSecond"] = Rate(count, committed),
                ["endToEndPerSecond"] = Rate(count, total),
                ["latencyMsP50"] = Math.Round(LoadReport.Percentile(latencies, 0.50), 1),
                ["latencyMsP95"] = Math.Round(LoadReport.Percentile(latencies, 0.95), 1),
                ["latencyMsP99"] = Math.Round(LoadReport.Percentile(latencies, 0.99), 1),
                ["latencyMsMax"] = Math.Round(latencies.Max(), 1)
            });

        sink.Received.Count.ShouldBe(count);
        sink.Received.Select(r => r.Number).Distinct().Count().ShouldBe(count);
        left.ShouldBe(0);
        Rate(count, total).ShouldBeGreaterThan(20);
        host.Errors.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_outbox_carries_five_thousand_messages_published_fifty_at_a_time_by_handlers()
    {
        const int handlers = 100;
        const int perHandler = 50;
        const int count = handlers * perHandler;
        var sink = new LoadSink();
        await using var host = await StartAsync(sink, outbox: true);
        await host.QueueOfAsync(typeof(LoadOrderConsumer));
        await host.QueueOfAsync(typeof(LoadFanOutConsumer));

        // What a handler does: several messages in one transaction. They share the handler's correlation id, so they are
        // one partition and are sent in order.
        var clock = Stopwatch.StartNew();
        await Parallel.ForEachAsync(Enumerable.Range(0, handlers), new ParallelOptions { MaxDegreeOfParallelism = 8 },
            async (h, token) =>
            {
                await using var scope = host.Services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IPublisher>()
                    .PublishAsync(new LoadFanOut { First = h * perHandler, Count = perHandler }, token);
                await scope.ServiceProvider.GetRequiredService<LoadDbContext>().SaveChangesAsync(token);
            });
        try
        {
            await Polling.WaitUntilAsync(() => sink.Received.Count >= count, TimeSpan.FromSeconds(60), pollMs: 100);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"DIAG received={sink.Received.Count} rowsLeft={await RowsLeftAsync(host)} " +
                $"errors=[{string.Join(" | ", host.Errors.Entries.Take(3).Select(e => e[..Math.Min(250, e.Length)]))}]");
        }

        var total = clock.Elapsed;

        await Polling.WaitUntilAsync(() => RowsLeftAsync(host).GetAwaiter().GetResult() == 0, TimeSpan.FromSeconds(30));
        var left = await RowsLeftAsync(host);

        var latencies = sink.Received.Select(r => r.LatencyMs).ToList();
        await LoadReport.WriteAsync("outbox-batched",
            new Dictionary<string, object>
            {
                ["messages"] = count, ["handlers"] = handlers, ["messagesPerHandler"] = perHandler, ["pollIntervalMs"] = 50
            },
            new Dictionary<string, object>
            {
                ["endToEndPerSecond"] = Rate(count, total),
                ["latencyMsP50"] = Math.Round(LoadReport.Percentile(latencies, 0.50), 1),
                ["latencyMsP95"] = Math.Round(LoadReport.Percentile(latencies, 0.95), 1),
                ["latencyMsP99"] = Math.Round(LoadReport.Percentile(latencies, 0.99), 1),
                ["latencyMsMax"] = Math.Round(latencies.Max(), 1)
            });

        sink.Received.Count.ShouldBe(count);
        sink.Received.Select(r => r.Number).Distinct().Count().ShouldBe(count);
        left.ShouldBe(0);
        Rate(count, total).ShouldBeGreaterThan(20);
        host.Errors.Entries.ShouldBeEmpty();
    }
}
