using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.Supervision;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.Tests.PipelineBehaviors;

public class PublisherReadyTests
{
    private sealed record Ping(string Value);

    private sealed class GatedConnector : IMessageBrokerConnector
    {
        public ReadySignal Ready { get; } = new();
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ReadyAsync(CancellationToken cancellationToken = default) => Ready.WaitAsync(cancellationToken);
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class RecordingClient : IClientConnector<Ping>
    {
        public int Sent { get; private set; }

        public Task SendAsync(Ping message, IContext context, CancellationToken token = default)
        {
            Sent++;
            return Task.CompletedTask;
        }
    }

    private static (IPublisher Publisher, GatedConnector Connector, RecordingClient Client) Build()
    {
        var connector = new GatedConnector();
        var client = new RecordingClient();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(_ => { });
        services.AddSingleton<IMessageBrokerConnector>(connector);
        services.AddSingleton<IClientConnector<Ping>>(client);
        var provider = services.BuildServiceProvider();
        return (provider.CreateScope().ServiceProvider.GetRequiredService<IPublisher>(), connector, client);
    }

    [Fact]
    public async Task Publish_waits_until_the_connector_is_ready()
    {
        var (publisher, connector, client) = Build();

        var publish = publisher.PublishAsync(new Ping("a"));
        await Task.Delay(100);
        publish.IsCompleted.ShouldBeFalse();
        client.Sent.ShouldBe(0);

        connector.Ready.Set();
        await publish.WaitAsync(TimeSpan.FromSeconds(5));
        client.Sent.ShouldBe(1);
    }

    [Fact]
    public async Task Publish_stops_waiting_when_its_token_is_canceled()
    {
        var (publisher, _, client) = Build();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Should.ThrowAsync<OperationCanceledException>(
            publisher.PublishAsync(new Ping("a"), cts.Token).WaitAsync(TimeSpan.FromSeconds(5)));
        client.Sent.ShouldBe(0);
    }

    [Fact]
    public async Task A_restart_makes_publishers_wait_again()
    {
        var signal = new ReadySignal();
        signal.Set();
        signal.Set(); // setting twice must not throw

        signal.Reset();
        var waiting = signal.WaitAsync();
        waiting.IsCompleted.ShouldBeFalse();
        signal.Reset(); // a start that failed before being ready keeps its waiters

        signal.Set();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
