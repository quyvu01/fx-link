using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.EntityFramework.Extensions;
using FxLink.Extensions;
using FxLink.IntegrationTests.Contracts;
using FxLink.IntegrationTests.Support;
using FxLink.Registries;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Reliability;

// What the outbox does when things go wrong, on real RabbitMQ and PostgreSQL:
//   1. two instances dispatching the same outbox still send every message exactly once;
//   2. a message committed while the broker is unreachable is sent when it comes back;
//   3. a process killed in the middle of dispatching loses nothing: another instance sends what is left.
// Delivery is at least once, so after a crash or an outage a message may arrive twice but never zero times; the tests say
// which of those they allow.
[Trait("Broker", "RabbitMq")]
[Trait("Database", "Postgres")]
[Trait("Guarantee", "Chaos")]
public class ChaosReliabilityTests
{
    public sealed class ChaosDbContext(DbContextOptions<ChaosDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddOutboxMessageEntity();
            base.OnModelCreating(modelBuilder);
        }
    }

    public sealed class Delivered
    {
        public ConcurrentQueue<Guid> Orders { get; } = new();
        public int Distinct => Orders.Distinct().Count();
    }

    public sealed class CrashOrderCollector(Delivered delivered) : IConsumer<CrashOrder>
    {
        public Task ConsumeAsync(IConsumeContext<CrashOrder> context, CancellationToken token = default)
        {
            delivered.Orders.Enqueue(context.Message.OrderId);
            return Task.CompletedTask;
        }
    }

    // The instance that receives: it has the consumer and the database, but no outbox, so it never sends anything.
    private static Task<ReliabilityHost> StartReceiverAsync(ReliabilityEnvironment environment, Delivered delivered) =>
        ReliabilityHost.StartAsync(
            (services, connectionString) =>
            {
                services.AddSingleton(delivered);
                services.AddDbContext<ChaosDbContext>(o => o.UseNpgsql(connectionString));
            },
            opts => opts.AddConsumer<CrashOrderCollector>(),
            async services =>
            {
                await using var scope = services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ChaosDbContext>().Database.EnsureCreatedAsync();
            },
            environment: environment);

    // An instance that sends: the outbox and its dispatcher, no consumers.
    private static Task<ReliabilityHost> StartSenderAsync(ReliabilityEnvironment environment,
        string brokerHost = null, int? brokerPort = null, bool waitUntilReady = true) => ReliabilityHost.StartAsync(
        (services, connectionString) =>
            services.AddDbContext<ChaosDbContext>(o => o.UseNpgsql(connectionString)),
        opts =>
        {
            // The default circuit breaker waits a minute after three failed starts before it tries again.
            opts.ConfigureSupervisor(s => s.CircuitBreakerResetTime = TimeSpan.FromSeconds(2));
            opts.UseOutbox(outbox =>
            {
                outbox.EntityFrameworkOutbox(ef => ef.AddDbContext<ChaosDbContext>());
                outbox.DispatcherOptions(d =>
                {
                    d.PollInterval = TimeSpan.FromMilliseconds(50);
                    d.LeaseDuration = TimeSpan.FromSeconds(2);
                    d.LeaseRenewInterval = TimeSpan.FromMilliseconds(500);
                });
            });
        },
        environment: environment, brokerHost: brokerHost, brokerPort: brokerPort, waitUntilReady: waitUntilReady);

    private static async Task<List<Guid>> CommitOrdersAsync(ReliabilityHost sender, int count)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var id = Guid.NewGuid();
            await using var scope = sender.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IPublisher>().PublishAsync(new CrashOrder { OrderId = id });
            await scope.ServiceProvider.GetRequiredService<ChaosDbContext>().SaveChangesAsync();
            ids.Add(id);
        }

        return ids;
    }

    private static async Task<int> OutboxRowsAsync(ReliabilityHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ChaosDbContext>().Set<OutboxMessage>().CountAsync();
    }

    [Fact]
    public async Task Two_instances_dispatching_the_same_outbox_send_every_message_exactly_once()
    {
        const int count = 200;
        var delivered = new Delivered();
        await using var environment = await ReliabilityEnvironment.CreateAsync();
        await using var receiver = await StartReceiverAsync(environment, delivered);
        await receiver.QueueOfAsync(typeof(CrashOrderCollector));
        await using var first = await StartSenderAsync(environment);
        await using var second = await StartSenderAsync(environment);

        var orders = (await Task.WhenAll(CommitOrdersAsync(first, count / 2), CommitOrdersAsync(second, count / 2)))
            .SelectMany(x => x).ToList();

        await Polling.WaitUntilAsync(() => delivered.Distinct >= count, TimeSpan.FromSeconds(60));
        await Task.Delay(TimeSpan.FromSeconds(2)); // a message sent by both instances would arrive about now
        delivered.Orders.Count.ShouldBe(count);
        delivered.Orders.OrderBy(x => x).ShouldBe(orders.OrderBy(x => x));
        (await OutboxRowsAsync(receiver)).ShouldBe(0);
        first.Errors.Entries.ShouldBeEmpty();
        second.Errors.Entries.ShouldBeEmpty();
    }

    // Regression: the dispatcher counted a send that failed because the broker was unreachable as an attempt at the
    // message, and after five of them dead-lettered it for good, so a few seconds without a broker lost everything
    // committed meanwhile.
    [Fact]
    public async Task A_message_committed_while_the_broker_is_unreachable_is_sent_when_it_comes_back()
    {
        var delivered = new Delivered();
        await using var environment = await ReliabilityEnvironment.CreateAsync();
        await using var receiver = await StartReceiverAsync(environment, delivered);
        await receiver.QueueOfAsync(typeof(CrashOrderCollector));

        // The sender reaches the broker through a proxy that can cut the connection; the receiver does not.
        await using var proxy = new BrokerProxy(RabbitMqBroker.Host, RabbitMqBroker.AmqpPort, FreePort());
        await proxy.StartAsync();
        await using var sender = await StartSenderAsync(environment, "127.0.0.1", proxy.ListenPort);

        var before = await CommitOrdersAsync(sender, 10);
        await Polling.WaitUntilAsync(() => delivered.Distinct >= 10, TimeSpan.FromSeconds(30));

        proxy.Cut();
        var during = await CommitOrdersAsync(sender, 30);
        await Task.Delay(TimeSpan.FromSeconds(3));
        delivered.Distinct.ShouldBe(10); // nothing can get through, and nothing was dropped on the way
        proxy.Restore();

        try
        {
            await Polling.WaitUntilAsync(() => delivered.Distinct >= 40, TimeSpan.FromSeconds(60));
        }
        catch (TimeoutException)
        {
            await using var diag = receiver.Services.CreateAsyncScope();
            var rows = await diag.ServiceProvider.GetRequiredService<ChaosDbContext>().Set<OutboxMessage>()
                .Select(m => new { m.DeadLetteredAt, m.AttemptCount }).ToListAsync();
            throw new TimeoutException($"DIAG deadLettered={rows.Count(r => r.DeadLetteredAt != null)} " +
                $"maxAttempts={rows.Max(r => r.AttemptCount)} " +
                $"delivered={delivered.Distinct} rows={await OutboxRowsAsync(receiver)} " +
                $"senderErrors={sender.Errors.Entries.Count} " +
                $"kinds={string.Join(" | ", sender.Errors.Entries.Select(e => e.Length > 220 ? e[..220] : e).Distinct().Take(4))}");
        }

        delivered.Orders.Distinct().OrderBy(x => x).ShouldBe(before.Concat(during).OrderBy(x => x));
        await Polling.WaitUntilAsync(() => OutboxRowsAsync(receiver).GetAwaiter().GetResult() == 0,
            TimeSpan.FromSeconds(30));
    }

    // One message in the whole outbox cannot be told from a message that is wrong by looking at the failures alone, so
    // only the connection state keeps it: it has to survive many more failed polls than MaxAttemptsBeforeDeadLetter.
    [Fact]
    public async Task A_single_message_committed_while_the_broker_is_unreachable_is_not_dead_lettered()
    {
        var delivered = new Delivered();
        await using var environment = await ReliabilityEnvironment.CreateAsync();
        await using var receiver = await StartReceiverAsync(environment, delivered);
        await receiver.QueueOfAsync(typeof(CrashOrderCollector));

        await using var proxy = new BrokerProxy(RabbitMqBroker.Host, RabbitMqBroker.AmqpPort, FreePort());
        await proxy.StartAsync();
        await using var sender = await StartSenderAsync(environment, "127.0.0.1", proxy.ListenPort);

        proxy.Cut();
        await Task.Delay(500); // the client notices the connection is gone
        var during = await CommitOrdersAsync(sender, 1);
        await Task.Delay(TimeSpan.FromSeconds(3));
        delivered.Distinct.ShouldBe(0);
        proxy.Restore();

        await Polling.WaitUntilAsync(() => delivered.Distinct >= 1, TimeSpan.FromSeconds(60));
        delivered.Orders.Distinct().ShouldBe(during);
    }

    // The broker is already gone when the application starts: no connection is ever made, so no connection event tells the
    // outbox. The failure of the connector's first start does.
    [Fact]
    public async Task A_message_committed_by_an_application_that_started_while_the_broker_was_down_is_kept_and_sent()
    {
        var delivered = new Delivered();
        await using var environment = await ReliabilityEnvironment.CreateAsync();
        await using var receiver = await StartReceiverAsync(environment, delivered);
        await receiver.QueueOfAsync(typeof(CrashOrderCollector));

        await using var proxy = new BrokerProxy(RabbitMqBroker.Host, RabbitMqBroker.AmqpPort, FreePort());
        await proxy.StartAsync();
        proxy.Cut();
        await using var sender = await StartSenderAsync(environment, "127.0.0.1", proxy.ListenPort,
            waitUntilReady: false);

        var during = await CommitOrdersAsync(sender, 1);
        await Task.Delay(TimeSpan.FromSeconds(6)); // far more attempts than MaxAttemptsBeforeDeadLetter
        delivered.Distinct.ShouldBe(0);
        // Known well before the 30 seconds a send waits for a connector that never becomes ready.
        sender.Services.GetRequiredService<FxLink.Supervision.IBrokerConnectionMonitor>().State
            .ShouldBe(FxLink.Supervision.BrokerConnectionState.Disconnected);
        proxy.Restore();

        try
        {
            await Polling.WaitUntilAsync(() => delivered.Distinct >= 1, TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            await using var diag = receiver.Services.CreateAsyncScope();
            var rows = await diag.ServiceProvider.GetRequiredService<ChaosDbContext>().Set<OutboxMessage>()
                .Select(m => new { m.DeadLetteredAt, m.AttemptCount }).ToListAsync();
            var monitor = sender.Services.GetRequiredService<FxLink.Supervision.IBrokerConnectionMonitor>();
            throw new TimeoutException($"DIAG rows={rows.Count} deadLettered={rows.Count(r => r.DeadLetteredAt != null)} " +
                $"attempts={string.Join(',', rows.Select(r => r.AttemptCount))} state={monitor.State} " +
                $"errors={sender.Errors.Entries.Count} kinds={string.Join(" | ", sender.Errors.Entries.Select(e => e.Length > 260 ? e[..260] : e).Distinct().Take(4))}");
        }

        delivered.Orders.Distinct().ShouldBe(during);
    }

    [Fact]
    public async Task A_process_killed_in_the_middle_of_dispatching_loses_nothing()
    {
        const int count = 200;
        var delivered = new Delivered();
        await using var environment = await ReliabilityEnvironment.CreateAsync();
        await using var receiver = await StartReceiverAsync(environment, delivered);
        await receiver.QueueOfAsync(typeof(CrashOrderCollector));

        using var child = StartCrashHost(environment, count);
        await WaitForLineAsync(child, "COMMITTED", TimeSpan.FromSeconds(90));
        child.Kill(entireProcessTree: true);
        await child.WaitForExitAsync();
        var sentBeforeDeath = delivered.Distinct;

        // Whatever the dead process had not marked as sent, its lease expires and another instance sends it.
        await using var survivor = await StartSenderAsync(environment);
        await Polling.WaitUntilAsync(() => delivered.Distinct >= count, TimeSpan.FromSeconds(60));
        await Polling.WaitUntilAsync(() => OutboxRowsAsync(receiver).GetAwaiter().GetResult() == 0,
            TimeSpan.FromSeconds(30));

        delivered.Distinct.ShouldBe(count);
        // At least once: a message the dead process sent but had not yet marked may arrive again, but not more than that.
        delivered.Orders.Count.ShouldBeLessThanOrEqualTo(count * 2);
        survivor.Errors.Entries.ShouldBeEmpty();
        sentBeforeDeath.ShouldBeLessThanOrEqualTo(count);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static Process StartCrashHost(ReliabilityEnvironment environment, int orders)
    {
        var dll = FindCrashHost();
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in new[]
                 {
                     dll, environment.ConnectionString, environment.Vhost, RabbitMqBroker.Host,
                     RabbitMqBroker.AmqpPort.ToString(), orders.ToString()
                 })
            info.ArgumentList.Add(argument);
        return Process.Start(info)!;
    }

    // The CrashHost project is built with the tests but not referenced, so find where its output went.
    private static string FindCrashHost()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null;
             directory = directory.Parent)
        {
            var project = Path.Combine(directory.FullName, "FxLink.IntegrationTests.CrashHost", "bin");
            if (!Directory.Exists(project)) continue;
            return Directory.EnumerateFiles(project, "FxLink.IntegrationTests.CrashHost.dll", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc).First();
        }

        throw new FileNotFoundException("FxLink.IntegrationTests.CrashHost has not been built.");
    }

    private static async Task WaitForLineAsync(Process process, string line, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            while (await process.StandardOutput.ReadLineAsync(cts.Token) is { } read)
                if (read == line)
                    return;
        }
        catch (OperationCanceledException)
        {
        }

        var error = process.HasExited ? await process.StandardError.ReadToEndAsync() : "(still running)";
        throw new InvalidOperationException($"The process never printed {line}. {error}");
    }
}
