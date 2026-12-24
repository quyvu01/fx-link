using System.Net;
using System.Net.Sockets;
using FxLink.Abstractions;
using FxLink.Entities;
using FxLink.EntityFramework.Extensions;
using FxLink.Extensions;
using FxLink.IntegrationTests.Contracts;
using FxLink.IntegrationTests.Support;
using FxLink.Nats.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;
using static FxLink.IntegrationTests.Reliability.ChaosReliabilityTests;

namespace FxLink.IntegrationTests.Reliability;

// The outage test of ChaosReliabilityTests on NATS JetStream: orders committed while the server is unreachable are sent
// when it is back, and none is dead-lettered. The sending instance reaches NATS through a proxy that can cut the
// connection; the receiving one does not.
[Trait("Broker", "Nats")]
[Trait("Database", "Postgres")]
[Trait("Guarantee", "Chaos")]
public class NatsOutageTests
{
    private static async Task<ServiceProvider> StartAsync(string stream, string connectionString, string natsUrl,
        Delivered delivered, bool sender, bool waitUntilReady = true)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(delivered);
        services.AddDbContext<ChaosDbContext>(o => o.UseNpgsql(connectionString));
        services.AddFxLink(opts =>
        {
            opts.ConfigureSupervisor(s => s.CircuitBreakerResetTime = TimeSpan.FromSeconds(2));
            if (!sender) opts.AddConsumer<CrashOrderCollector>();
            opts.AddNats(c =>
            {
                c.Server(natsUrl);
                c.StreamName(stream);
                c.SubjectPrefix(stream);
            });
            if (sender)
                opts.UseOutbox(outbox =>
                {
                    outbox.EntityFrameworkOutbox(ef => ef.AddDbContext<ChaosDbContext>());
                    outbox.DispatcherOptions(d =>
                    {
                        d.PollInterval = TimeSpan.FromMilliseconds(50);
                        // The NATS client waits for the connection to come back instead of failing at once, so a send during
                        // an outage fails by timing out. A short timeout makes that happen within the test.
                        d.SendTimeout = TimeSpan.FromMilliseconds(300);
                    });
                });
        });

        var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ChaosDbContext>().Database.EnsureCreatedAsync();
        foreach (var hosted in provider.GetServices<IHostedService>()) await hosted.StartAsync(CancellationToken.None);
        if (waitUntilReady)
            await provider.GetRequiredService<IMessageBrokerConnector>().ReadyAsync().WaitAsync(TimeSpan.FromSeconds(30));
        return provider;
    }

    private static async Task StopAsync(ServiceProvider provider)
    {
        foreach (var hosted in provider.GetServices<IHostedService>().Reverse())
            try
            {
                await hosted.StopAsync(CancellationToken.None);
            }
            catch
            {
                // Stopping a host whose server is gone is not what the test is about.
            }

        await provider.DisposeAsync();
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<List<Guid>> CommitAsync(ServiceProvider sender, int count)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var id = Guid.NewGuid();
            await using var scope = sender.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IPublisher>().PublishAsync(new CrashOrder { OrderId = id });
            await scope.ServiceProvider.GetRequiredService<ChaosDbContext>().SaveChangesAsync();
            ids.Add(id);
        }

        return ids;
    }

    private static async Task<int> RowsAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ChaosDbContext>().Set<OutboxMessage>().CountAsync();
    }

    [Fact]
    public async Task A_message_committed_while_nats_is_unreachable_is_sent_when_it_comes_back()
    {
        await NatsBroker.EnsureAsync();
        var connectionString = await PostgresDatabase.CreateDatabaseAsync();
        var stream = $"fxlinkoutage{Guid.NewGuid():N}";
        var delivered = new Delivered();

        await using var proxy = new BrokerProxy(NatsBroker.Host, NatsBroker.Port, FreePort());
        await proxy.StartAsync();

        var receiver = await StartAsync(stream, connectionString, NatsBroker.Url, delivered, sender: false);
        var sender = await StartAsync(stream, connectionString, $"nats://127.0.0.1:{proxy.ListenPort}", delivered,
            sender: true);
        try
        {
            var before = await CommitAsync(sender, 10);
            await Polling.WaitUntilAsync(() => delivered.Distinct >= 10, TimeSpan.FromSeconds(30));

            proxy.Cut();
            var during = await CommitAsync(sender, 30);
            await Task.Delay(TimeSpan.FromSeconds(3)); // many polls: five failed ones used to dead-letter a message
            delivered.Distinct.ShouldBe(10);
            proxy.Restore();

            await Polling.WaitUntilAsync(() => delivered.Distinct >= 40, TimeSpan.FromSeconds(60));
            delivered.Orders.Distinct().OrderBy(x => x).ShouldBe(before.Concat(during).OrderBy(x => x));
            await Polling.WaitUntilAsync(() => RowsAsync(receiver).GetAwaiter().GetResult() == 0,
                TimeSpan.FromSeconds(30));
        }
        finally
        {
            await StopAsync(sender);
            await StopAsync(receiver);
        }
    }

    // One message in the whole outbox cannot be told from a message that is wrong by looking at the failures alone, so
    // only the connection state keeps it: it has to survive many more failed polls than MaxAttemptsBeforeDeadLetter.
    [Fact]
    public async Task A_single_message_committed_while_nats_is_unreachable_is_not_dead_lettered()
    {
        await NatsBroker.EnsureAsync();
        var connectionString = await PostgresDatabase.CreateDatabaseAsync();
        var stream = $"fxlinkone{Guid.NewGuid():N}";
        var delivered = new Delivered();

        await using var proxy = new BrokerProxy(NatsBroker.Host, NatsBroker.Port, FreePort());
        await proxy.StartAsync();

        var receiver = await StartAsync(stream, connectionString, NatsBroker.Url, delivered, sender: false);
        var sender = await StartAsync(stream, connectionString, $"nats://127.0.0.1:{proxy.ListenPort}", delivered,
            sender: true);
        try
        {
            proxy.Cut();
            await Task.Delay(500); // the client notices the connection is gone
            var during = await CommitAsync(sender, 1);
            await Task.Delay(TimeSpan.FromSeconds(6)); // at least five timed-out sends
            delivered.Distinct.ShouldBe(0);
            proxy.Restore();

            await Polling.WaitUntilAsync(() => delivered.Distinct >= 1, TimeSpan.FromSeconds(60));
            delivered.Orders.Distinct().ShouldBe(during);
        }
        finally
        {
            await StopAsync(sender);
            await StopAsync(receiver);
        }
    }

    // The server is already gone when the application starts, so no connection is ever opened and no event tells the
    // outbox: sending has to find that out by itself.
    [Fact]
    public async Task A_message_committed_by_an_application_that_started_while_nats_was_down_is_kept_and_sent()
    {
        await NatsBroker.EnsureAsync();
        var connectionString = await PostgresDatabase.CreateDatabaseAsync();
        var stream = $"fxlinkstart{Guid.NewGuid():N}";
        var delivered = new Delivered();

        await using var proxy = new BrokerProxy(NatsBroker.Host, NatsBroker.Port, FreePort());
        await proxy.StartAsync();

        var receiver = await StartAsync(stream, connectionString, NatsBroker.Url, delivered, sender: false);
        proxy.Cut();
        var sender = await StartAsync(stream, connectionString, $"nats://127.0.0.1:{proxy.ListenPort}", delivered,
            sender: true, waitUntilReady: false);
        try
        {
            var during = await CommitAsync(sender, 1);
            await Task.Delay(TimeSpan.FromSeconds(6)); // far more attempts than MaxAttemptsBeforeDeadLetter
            delivered.Distinct.ShouldBe(0);
            sender.GetRequiredService<FxLink.Supervision.IBrokerConnectionMonitor>().State
                .ShouldBe(FxLink.Supervision.BrokerConnectionState.Disconnected);
            proxy.Restore();

            await Polling.WaitUntilAsync(() => delivered.Distinct >= 1, TimeSpan.FromSeconds(60));
            delivered.Orders.Distinct().ShouldBe(during);
        }
        finally
        {
            await StopAsync(sender);
            await StopAsync(receiver);
        }
    }
}
