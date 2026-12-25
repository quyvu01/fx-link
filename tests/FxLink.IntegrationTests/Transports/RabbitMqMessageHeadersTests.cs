using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using FxLink.RabbitMq.Extensions;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// What a reader of the broker message that doesn't use FxLink sees: the AMQP properties and headers, not the body.
[Trait("Broker", "RabbitMq")]
public class RabbitMqMessageHeadersTests
{
    private static string Text(object value) => value switch
    {
        byte[] bytes => Encoding.UTF8.GetString(bytes),
        string text => text,
        _ => value.ToString()
    };

    [Fact]
    public async Task A_published_message_shows_its_ids_and_its_exposed_headers_on_the_broker()
    {
        await RabbitMqBroker.EnsureAsync();
        var vhost = $"fxlink-headers-{Guid.NewGuid():N}";
        var escaped = Uri.EscapeDataString(vhost);
        using var http = new HttpClient { BaseAddress = new Uri(RabbitMqBroker.ManagementUrl) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            RabbitMqBroker.ManagementAuthorization);
        (await http.PutAsync($"/api/vhosts/{escaped}", new StringContent("{}", Encoding.UTF8, "application/json")))
            .EnsureSuccessStatusCode();
        (await http.PutAsync($"/api/permissions/{escaped}/guest",
                new StringContent("""{"configure":".*","write":".*","read":".*"}""", Encoding.UTF8,
                    "application/json")))
            .EnsureSuccessStatusCode();

        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddFxLink(o =>
            {
                o.AddConsumer<RequeueProbeConsumer>();
                o.AddRabbitMq(c => c.Host(RabbitMqBroker.Host, vhost, RabbitMqBroker.AmqpPort));
            });
            await using var provider = services.BuildServiceProvider();
            var connector = provider.GetRequiredService<IMessageBrokerConnector>();
            using var cts = new CancellationTokenSource();
            var startTask = connector.StartAsync(cts.Token);
            try
            {
                await connector.WaitUntilReadyAsync(startTask);

                var factory = new ConnectionFactory
                    { HostName = RabbitMqBroker.Host, Port = RabbitMqBroker.AmqpPort, VirtualHost = vhost };
                await using var connection = await factory.CreateConnectionAsync();
                await using var channel = await connection.CreateChannelAsync();

                // A queue of our own on the message's exchange, to read what the broker holds.
                string exchange = null;
                await Polling.WaitUntilAsync(() =>
                {
                    using var exchanges = JsonDocument.Parse(http.GetStringAsync($"/api/exchanges/{escaped}")
                        .GetAwaiter().GetResult());
                    exchange = exchanges.RootElement.EnumerateArray().Select(e => e.GetProperty("name").GetString())
                        .FirstOrDefault(n => n!.EndsWith("requeueprobe", StringComparison.OrdinalIgnoreCase));
                    return exchange is not null;
                }, TimeSpan.FromSeconds(20), pollMs: 200);
                var spy = (await channel.QueueDeclareAsync(exclusive: true)).QueueName;
                await channel.QueueBindAsync(spy, exchange!, string.Empty);

                var messageId = Guid.Empty;
                await using (var scope = provider.CreateAsyncScope())
                {
                    var id = Guid.NewGuid();
                    await scope.ServiceProvider.GetRequiredService<IPublisher>().PublishAsync(
                        new RequeueProbe { Id = id }, c =>
                        {
                            c.Headers.Set("tenant", "acme");
                                                        messageId = c.MessageId;
                        });
                }

                BasicGetResult result = null;
                await Polling.WaitUntilAsync(() =>
                {
                    result = channel.BasicGetAsync(spy, autoAck: true).GetAwaiter().GetResult();
                    return result is not null;
                }, TimeSpan.FromSeconds(20), pollMs: 200);

                var props = result!.BasicProperties;
                props.MessageId.ShouldBe(messageId.ToString("D"));
                props.CorrelationId.ShouldNotBeNullOrEmpty();
                props.ContentType.ShouldBe("application/json");
                props.Timestamp.UnixTime.ShouldBeGreaterThan(0);
                var headers = props.Headers!;
                Text(headers[MessagingConstants.Headers.MessageIdKey]!).ShouldBe(messageId.ToString("D"));
                Text(headers[MessagingConstants.Headers.CorrelationIdKey]!).ShouldBe(props.CorrelationId);
                headers.ContainsKey(MessagingConstants.Headers.SentTimeKey).ShouldBeTrue();
                Text(headers["tenant"]!).ShouldBe("acme");
                headers.ContainsKey(MessagingConstants.Headers.MessageTypeKey).ShouldBeTrue();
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
        finally
        {
            await http.DeleteAsync($"/api/vhosts/{escaped}");
        }
    }
}
