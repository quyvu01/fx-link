using System.Net;
using System.Net.Sockets;
using Amazon;
using FxLink.Abstractions;
using FxLink.Aws.Sqs.Extensions;
using FxLink.Entities;
using FxLink.EntityFramework.Extensions;
using FxLink.Extensions;
using FxLink.IntegrationTests.Contracts;
using FxLink.IntegrationTests.Support;
using FxLink.Supervision;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;
using static FxLink.IntegrationTests.Reliability.ChaosReliabilityTests;

namespace FxLink.IntegrationTests.Reliability;

// The outage tests of ChaosReliabilityTests on SQS and SNS (LocalStack): orders committed while AWS is unreachable are sent
// when it is back, and none is dead-lettered. The sending instance reaches LocalStack through a proxy that can cut the
// connection; the receiving one does not. LocalStack long-polls up to 20 seconds per receive, so delivery is slow.
[Trait("Broker", "Sqs")]
[Trait("Database", "Postgres")]
[Trait("Guarantee", "Chaos")]
public class SqsOutageTests
{
    private static async Task<ServiceProvider> StartAsync(string connectionString, string serviceUrl, Delivered delivered,
        bool sender, bool waitUntilReady = true, TimeSpan? sendTimeout = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(delivered);
        services.AddDbContext<ChaosDbContext>(o => o.UseNpgsql(connectionString));
        services.AddFxLink(opts =>
        {
            // The default circuit breaker waits a minute after three failed starts before it tries again.
            opts.ConfigureSupervisor(s => s.CircuitBreakerResetTime = TimeSpan.FromSeconds(2));
            if (!sender) opts.AddConsumer<CrashOrderCollector>();
            opts.AddSqs(c => c.Region(RegionEndpoint.USEast1, credential =>
            {
                credential.AccessKeyId("test");
                credential.SecretAccessKey("test");
                credential.ServiceUrl(serviceUrl);
            }));
            if (sender)
                opts.UseOutbox(outbox =>
                {
                    outbox.EntityFrameworkOutbox(ef => ef.AddDbContext<ChaosDbContext>());
                    outbox.DispatcherOptions(d =>
                    {
                        d.PollInterval = TimeSpan.FromMilliseconds(50);
                        // The SDK retries a failed call a few times, so one attempt at a message takes seconds. Two
                        // attempts to dead-letter make a short outage enough to tell a count of attempts from the state.
                        d.MaxAttemptsBeforeDeadLetter = 2;
                        if (sendTimeout is { } timeout) d.SendTimeout = timeout;
                    });
                });
        });

        var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ChaosDbContext>().Database.EnsureCreatedAsync();
        foreach (var hosted in provider.GetServices<IHostedService>()) await hosted.StartAsync(CancellationToken.None);
        if (waitUntilReady)
            await provider.GetRequiredService<IMessageBrokerConnector>().ReadyAsync().WaitAsync(TimeSpan.FromSeconds(60));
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

    // The AWS SDK retries a call that cannot connect for a good while, so what tells the outbox that AWS is unreachable (the
    // failure, or its SendTimeout of 30 seconds) arrives well after the cut.
    private static Task WaitUntilDisconnectedAsync(ServiceProvider sender) => Polling.WaitUntilAsync(
        () => sender.GetRequiredService<IBrokerConnectionMonitor>().State == BrokerConnectionState.Disconnected,
        TimeSpan.FromSeconds(180));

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

    private static async Task<int> DeadLetteredAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ChaosDbContext>().Set<OutboxMessage>()
            .CountAsync(m => m.DeadLetteredAt != null);
    }

    [Fact]
    public async Task A_message_committed_while_aws_is_unreachable_is_sent_when_it_comes_back()
    {
        await SqsBroker.EnsureAsync();
        var connectionString = await PostgresDatabase.CreateDatabaseAsync();
        var delivered = new Delivered();

        await using var proxy = new BrokerProxy("localhost", new Uri(SqsBroker.Url).Port, FreePort());
        await proxy.StartAsync();

        var receiver = await StartAsync(connectionString, SqsBroker.Url, delivered, sender: false);
        var sender = await StartAsync(connectionString, $"http://127.0.0.1:{proxy.ListenPort}", delivered, sender: true);
        try
        {
            var before = await CommitAsync(sender, 5);
            await Polling.WaitUntilAsync(() => delivered.Distinct >= 5, TimeSpan.FromSeconds(90));

            proxy.Cut();
            var during = await CommitAsync(sender, 10);
            await WaitUntilDisconnectedAsync(sender);
            await Task.Delay(TimeSpan.FromSeconds(10)); // more attempts than the two that used to dead-letter a message
            delivered.Distinct.ShouldBe(5);
            sender.GetRequiredService<IBrokerConnectionMonitor>().State.ShouldBe(BrokerConnectionState.Disconnected);
            proxy.Restore();

            await Polling.WaitUntilAsync(() => delivered.Distinct >= 15, TimeSpan.FromSeconds(120));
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
    // only what the transport recognises as AWS being unreachable keeps it, however many attempts pass.
    [Fact]
    public async Task A_single_message_committed_while_aws_is_unreachable_is_not_dead_lettered()
    {
        await SqsBroker.EnsureAsync();
        var connectionString = await PostgresDatabase.CreateDatabaseAsync();
        var delivered = new Delivered();

        await using var proxy = new BrokerProxy("localhost", new Uri(SqsBroker.Url).Port, FreePort());
        await proxy.StartAsync();

        var receiver = await StartAsync(connectionString, SqsBroker.Url, delivered, sender: false);
        // A send that takes longer than SendTimeout is also treated as AWS being unreachable. Out of the way here, so that
        // it is the failure of the SDK itself that has to be recognised, and the test fails when it is not.
        var sender = await StartAsync(connectionString, $"http://127.0.0.1:{proxy.ListenPort}", delivered, sender: true,
            sendTimeout: TimeSpan.FromMinutes(5));
        try
        {
            proxy.Cut();
            var during = await CommitAsync(sender, 1);
            await WaitUntilDisconnectedAsync(sender);
            await Task.Delay(TimeSpan.FromSeconds(60)); // several more failed attempts, each one of SDK retries
            delivered.Distinct.ShouldBe(0);
            (await RowsAsync(receiver)).ShouldBe(1);
            (await DeadLetteredAsync(receiver)).ShouldBe(0);
            proxy.Restore();

            await Polling.WaitUntilAsync(() => delivered.Distinct >= 1, TimeSpan.FromSeconds(120));
            delivered.Orders.Distinct().ShouldBe(during);
        }
        finally
        {
            await StopAsync(sender);
            await StopAsync(receiver);
        }
    }

    // AWS is already unreachable when the application starts, so no call ever succeeds and nothing tells the outbox
    // except the failure of the connector's first start.
    [Fact]
    public async Task A_message_committed_by_an_application_that_started_while_aws_was_unreachable_is_kept_and_sent()
    {
        await SqsBroker.EnsureAsync();
        var connectionString = await PostgresDatabase.CreateDatabaseAsync();
        var delivered = new Delivered();

        await using var proxy = new BrokerProxy("localhost", new Uri(SqsBroker.Url).Port, FreePort());
        await proxy.StartAsync();

        var receiver = await StartAsync(connectionString, SqsBroker.Url, delivered, sender: false);
        proxy.Cut();
        var sender = await StartAsync(connectionString, $"http://127.0.0.1:{proxy.ListenPort}", delivered, sender: true,
            waitUntilReady: false);
        try
        {
            var during = await CommitAsync(sender, 1);
            await WaitUntilDisconnectedAsync(sender);
            await Task.Delay(TimeSpan.FromSeconds(10));
            delivered.Distinct.ShouldBe(0);
            sender.GetRequiredService<IBrokerConnectionMonitor>().State.ShouldBe(BrokerConnectionState.Disconnected);
            proxy.Restore();

            await Polling.WaitUntilAsync(() => delivered.Distinct >= 1, TimeSpan.FromSeconds(120));
            delivered.Orders.Distinct().ShouldBe(during);
        }
        finally
        {
            await StopAsync(sender);
            await StopAsync(receiver);
        }
    }
}
