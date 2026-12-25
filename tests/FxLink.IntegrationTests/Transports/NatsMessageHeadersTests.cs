using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using FxLink.Nats.Extensions;
using Microsoft.Extensions.DependencyInjection;
using NATS.Client.Core;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// What a reader of the NATS message that doesn't use FxLink sees: its headers, not the body.
[Trait("Broker", "Nats")]
public class NatsMessageHeadersTests
{
    [Fact]
    public async Task A_published_message_shows_its_ids_and_its_exposed_headers_on_the_broker()
    {
        await NatsBroker.EnsureAsync();
        var stream = $"HEADERS{Guid.NewGuid():N}";

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(o =>
        {
            o.AddConsumer<RequeueProbeConsumer>();
            o.AddNats(c =>
            {
                c.Server(NatsBroker.Url);
                c.StreamName(stream);
                c.SubjectPrefix(stream.ToLowerInvariant());
            });
        });
        await using var provider = services.BuildServiceProvider();
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();
        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);

            // A plain subscription sees what is published to the stream's subjects. Awaited, so that it is in place
            // on the server before anything is published: a plain subscription is not replayed what it missed.
            await using var raw = new NatsConnection(new NatsOpts { Url = NatsBroker.Url });
            await using var subscription = await raw.SubscribeCoreAsync<string>($"{stream.ToLowerInvariant()}.>");
            await raw.PingAsync();

            var messageId = Guid.Empty;
            await using (var scope = provider.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<IPublisher>().PublishAsync(
                    new RequeueProbe { Id = Guid.NewGuid() }, c =>
                    {
                        c.Headers.Set("tenant", "acme");
                                                messageId = c.MessageId;
                    });
            }

            NatsHeaders headers = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await foreach (var message in subscription.Msgs.ReadAllAsync(timeout.Token))
            {
                if (message.Headers is not { } found || !found.ContainsKey(MessagingConstants.Headers.MessageIdKey))
                    continue;
                headers = found;
                break;
            }

            headers.ShouldNotBeNull();
            headers[MessagingConstants.Headers.MessageIdKey].ToString().ShouldBe(messageId.ToString("D"));
            headers.ContainsKey(MessagingConstants.Headers.CorrelationIdKey).ShouldBeTrue();
            headers.ContainsKey(MessagingConstants.Headers.SentTimeKey).ShouldBeTrue();
            headers["tenant"].ToString().ShouldBe("acme");
            headers.ContainsKey("MessageType").ShouldBeTrue();
        }
        finally
        {
            await cts.CancelAsync();
            try
            {
                await connector.StopAsync();
                await startTask;
            }
            catch
            {
            }
        }
    }
}
