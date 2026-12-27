using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using FxLink.Abstractions;
using FxLink.Azure.ServiceBus.Extensions;
using FxLink.Azure.ServiceBus.Topology;
using FxLink.Configurators;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// What a reader of the Service Bus message that doesn't use FxLink sees: its properties and its application
// properties, not the body. A subscription of our own, taking every message, is added to the topic of the message
// next to the consumer's.
[Trait("Broker", "ServiceBus")]
public class ServiceBusMessageHeadersTests
{
    private static async Task<ServiceBusReceivedMessage> PublishAndReadAsync(Action<FxLink.Contexts.IPublishContext> publish)
    {
        await ServiceBusBroker.EnsureAsync();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(o =>
        {
            o.AddConsumer<RequeueProbeConsumer>();
            o.AddServiceBus(c =>
            {
                c.ConnectionString(ServiceBusBroker.ConnectionString);
                c.AutoProvision(false);
            });
        });
        await using var provider = services.BuildServiceProvider();
        await ServiceBusBroker.ProvisionAsync(provider);

        var topic = JsonDocument.Parse(provider.GetRequiredService<IServiceBusTopologyExporter>().ToEmulatorConfigJson())
            .RootElement.GetProperty("UserConfig").GetProperty("Namespaces")[0].GetProperty("Topics").EnumerateArray()
            .Single(t => t.GetProperty("Name").GetString()!.Contains(nameof(RequeueProbe),
                StringComparison.OrdinalIgnoreCase)).GetProperty("Name").GetString()!;
        var mine = $"headers-{Guid.NewGuid():N}"[..24];
        await new ServiceBusAdministrationClient(ServiceBusBroker.AdministrationConnectionString)
            .CreateSubscriptionAsync(new CreateSubscriptionOptions(topic, mine), new CreateRuleOptions("all", new TrueRuleFilter()));

        var connector = provider.GetRequiredService<IMessageBrokerConnector>();
        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);

            await using (var scope = provider.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<IPublisher>()
                    .PublishAsync(new RequeueProbe { Id = Guid.NewGuid() }, publish);

            await using var client = new ServiceBusClient(ServiceBusBroker.ConnectionString);
            await using var receiver = client.CreateReceiver(topic, mine);
            var message = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(60));
            message.ShouldNotBeNull("The message never reached the subscription of the test.");
            return message;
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

    [Fact]
    public async Task A_published_message_shows_its_ids_and_its_headers_on_the_broker()
    {
        var messageId = Guid.Empty;

        var message = await PublishAndReadAsync(c =>
        {
            c.Headers.Set("tenant", "acme");
            messageId = c.MessageId;
        });

        message.MessageId.ShouldBe(messageId.ToString());
        message.CorrelationId.ShouldNotBeNullOrEmpty();
        message.ContentType.ShouldBe("application/json");
        message.ApplicationProperties[MessagingConstants.Headers.MessageIdKey].ShouldBe(messageId.ToString("D"));
        message.ApplicationProperties.ContainsKey(MessagingConstants.Headers.CorrelationIdKey).ShouldBeTrue();
        message.ApplicationProperties["tenant"].ShouldBe("acme");
    }

    [Fact]
    public async Task A_header_longer_than_service_bus_allows_is_cut_and_does_not_fail_the_publish()
    {
        var message = await PublishAndReadAsync(c =>
        {
            c.Headers.Set("long", new string('x', 40_000));
            c.Headers.Set("tenant", "acme");
        });

        ((string)message.ApplicationProperties["long"]).Length.ShouldBeLessThanOrEqualTo(16383);
        message.ApplicationProperties["tenant"].ShouldBe("acme");
    }
}
