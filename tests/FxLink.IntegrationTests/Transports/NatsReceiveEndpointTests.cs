using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using FxLink.Nats.Extensions;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using NATS.Client.Core;
using NATS.Client.JetStream;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// ReceiveEndpoint names the durable consumer of a consumer; AutoDeleteOnIdle is the inactive threshold of it.
public class NatsReceiveEndpointTests
{
    public sealed record NatsEndpointPing(string Text);

    public sealed class NamedConsumer : IConsumer<NatsEndpointPing>
    {
        public Task ConsumeAsync(IConsumeContext<NatsEndpointPing> context, CancellationToken token = default) =>
            Task.CompletedTask;
    }

    public sealed class TemporaryConsumer : IConsumer<NatsEndpointPing>
    {
        public Task ConsumeAsync(IConsumeContext<NatsEndpointPing> context, CancellationToken token = default) =>
            Task.CompletedTask;
    }

    public sealed class NamedDefinition : ConsumerDefinition<NamedConsumer>
    {
        public override void Configure(IConsumerConfigurator<NamedConsumer> options) =>
            options.ReceiveEndpoint(new Uri("queue:named-endpoint"));
    }

    public sealed class TemporaryDefinition : ConsumerDefinition<TemporaryConsumer>
    {
        public override void Configure(IConsumerConfigurator<TemporaryConsumer> options) =>
            options.ReceiveEndpoint(new Uri("queue:temporary-endpoint"), e => e.AutoDeleteOnIdle(TimeSpan.FromMinutes(7)));
    }

    [Fact]
    public async Task The_endpoint_names_the_durable_and_the_idle_time_is_its_inactive_threshold()
    {
        if (!await LocalBrokers.IsReachableAsync("localhost", 4222))
            return; // No local NATS container reachable — skipped, not failed.

        var stream = $"FxLinkEndpoint{Guid.NewGuid():N}";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(opts =>
        {
            opts.AddNats(c =>
            {
                c.Server("nats://localhost:4222");
                c.StreamName(stream);
                c.SubjectPrefix(stream.ToLowerInvariant());
            });
            opts.AddConsumer<NamedConsumer>();
            opts.AddConsumer<TemporaryConsumer>();
            opts.AddConsumerDefinition<NamedDefinition>();
            opts.AddConsumerDefinition<TemporaryDefinition>();
        });
        await using var provider = services.BuildServiceProvider();
        await using var nats = new NatsConnection(new NatsOpts { Url = "nats://localhost:4222" });
        var js = new NatsJSContext(nats);
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();

        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);

            var named = await js.GetConsumerAsync(stream, "named-endpoint");
            named.Info.Config.InactiveThreshold.ShouldBe(TimeSpan.Zero); // kept
            var temporary = await js.GetConsumerAsync(stream, "temporary-endpoint");
            temporary.Info.Config.InactiveThreshold.ShouldBe(TimeSpan.FromMinutes(7));
            // The consumer of the dead letters goes with it.
            (await js.GetConsumerAsync(stream, "temporary-endpoint-deadletter")).Info.Config.InactiveThreshold
                .ShouldBe(TimeSpan.FromMinutes(7));
        }
        finally
        {
            await cts.CancelAsync();
            try { await startTask; } catch (OperationCanceledException) { }
            await js.DeleteStreamAsync(stream);
        }
    }
}
