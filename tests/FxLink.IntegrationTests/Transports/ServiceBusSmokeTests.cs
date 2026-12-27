using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using FxLink.IntegrationTests.Support;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

[Trait("Broker", "ServiceBus")]
public class ServiceBusSmokeTests
{
    [Fact]
    public async Task The_emulator_starts_and_its_administration_client_can_create_a_topic()
    {
        await ServiceBusBroker.EnsureAsync();

        var admin = new ServiceBusAdministrationClient(ServiceBusBroker.AdministrationConnectionString);
        await admin.CreateTopicAsync("smoke-topic");
        await admin.CreateSubscriptionAsync("smoke-topic", "smoke-sub");
        (await admin.TopicExistsAsync("smoke-topic")).Value.ShouldBeTrue();

        await using var client = new ServiceBusClient(ServiceBusBroker.ConnectionString);
        await using var sender = client.CreateSender("smoke-topic");
        await sender.SendMessageAsync(new ServiceBusMessage("hello"));
        await using var receiver = client.CreateReceiver("smoke-topic", "smoke-sub");
        var received = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(20));
        received.Body.ToString().ShouldBe("hello");
    }
}
