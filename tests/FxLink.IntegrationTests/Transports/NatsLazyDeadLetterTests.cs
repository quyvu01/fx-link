using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.IntegrationTests.Support;
using FxLink.Nats.Extensions;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using NATS.Client.Core;
using NATS.Client.JetStream;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// The durable consumer that keeps the dead letters of a consumer is made by the first dead letter, not when the consumer
// starts. It has to be there before the message is parked, since a consumer only receives what is published after it exists.
[Trait("Broker", "Nats")]
public class NatsLazyDeadLetterTests
{
    public sealed record NatsPoison(Guid Id);

    public sealed class PoisonConsumer : IConsumer<NatsPoison>
    {
        public Task ConsumeAsync(IConsumeContext<NatsPoison> context, CancellationToken token = default) =>
            throw new InvalidDataException("cannot be handled");
    }

    public sealed class PoisonDefinition : ConsumerDefinition<PoisonConsumer>
    {
        public override void Configure(IConsumerConfigurator<PoisonConsumer> options)
        {
            options.ReceiveEndpoint(new Uri("queue:lazy-dead-letter"), e => e.AutoDeleteOnIdle(TimeSpan.FromMinutes(7)));
            options.UseMessageRetry(retry => retry.Ignore<InvalidDataException>());
        }
    }

    [Fact]
    public async Task The_dead_letter_consumer_is_made_by_the_first_dead_letter_and_holds_it()
    {
        await NatsBroker.EnsureAsync();

        var stream = $"FxLinkLazy{Guid.NewGuid():N}";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(opts =>
        {
            opts.AddNats(c =>
            {
                c.Server(NatsBroker.Url);
                c.StreamName(stream);
                c.SubjectPrefix(stream.ToLowerInvariant());
            });
            opts.AddConsumer<PoisonConsumer>();
            opts.AddConsumerDefinition<PoisonDefinition>();
        });
        await using var provider = services.BuildServiceProvider();
        await using var nats = new NatsConnection(new NatsOpts { Url = NatsBroker.Url });
        var js = new NatsJSContext(nats);
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();

        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);
            (await js.GetConsumerAsync(stream, "lazy-dead-letter")).ShouldNotBeNull();
            await Should.ThrowAsync<NatsJSApiException>(async () =>
                await js.GetConsumerAsync(stream, "lazy-dead-letter-deadletter"));

            await provider.GetRequiredService<IPublisher>().PublishAsync(new NatsPoison(Guid.NewGuid()));

            await Polling.WaitUntilAsync(() =>
            {
                try
                {
                    var info = js.GetConsumerAsync(stream, "lazy-dead-letter-deadletter").AsTask().GetAwaiter()
                        .GetResult().Info;
                    return info.NumPending + (ulong)info.NumAckPending >= 1;
                }
                catch (NatsJSApiException)
                {
                    return false;
                }
            }, TimeSpan.FromSeconds(30), pollMs: 250);

            var deadLetters = await js.GetConsumerAsync(stream, "lazy-dead-letter-deadletter");
            (deadLetters.Info.NumPending + (ulong)deadLetters.Info.NumAckPending).ShouldBe(1UL);
            deadLetters.Info.Config.InactiveThreshold.ShouldBe(TimeSpan.FromMinutes(7));
        }
        finally
        {
            await cts.CancelAsync();
            try { await startTask; } catch (OperationCanceledException) { }
            await js.DeleteStreamAsync(stream);
        }
    }
}
