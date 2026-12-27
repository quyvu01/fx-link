using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FxLink.Abstractions;
using FxLink.Azure.ServiceBus.Extensions;
using FxLink.Azure.ServiceBus.Topology;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// What Service Bus does with a message whose pipeline fails in a way FxLink's own retry does not handle: it is
// abandoned, so it is delivered again, and after MaxDeliveryCount deliveries the broker moves it to the dead-letter
// queue of the subscription. Against the Azure Service Bus emulator (see ServiceBusBroker).
[Trait("Broker", "ServiceBus")]
public class ServiceBusFailureTests
{
    private static ServiceProvider BuildProvider(int? maxDeliveryCount)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(opts =>
        {
            opts.AddConsumersFromAssemblies(typeof(RequeueProbeConsumer).Assembly);
            opts.AddConsumerDefinitionsFromAssemblies(typeof(RequeueProbeConsumer).Assembly);
            opts.AddMessageDefinitionsFromAssemblies(typeof(RequeueProbeConsumer).Assembly);
            opts.AddConsumerPipelineBehaviors(c => c.Of<FailFirstDeliveryBehavior>());
            opts.AddServiceBus(c =>
            {
                c.ConnectionString(ServiceBusBroker.ConnectionString);
                c.AutoProvision(false);
                if (maxDeliveryCount is { } count) c.MaxDeliveryCount(count);
            });
        });
        return services.BuildServiceProvider();
    }

    private static async Task RunAsync(int? maxDeliveryCount, Func<ServiceProvider, Guid, Task> assert)
    {
        await ServiceBusBroker.EnsureAsync();
        await using var provider = BuildProvider(maxDeliveryCount);
        await ServiceBusBroker.ProvisionAsync(provider);
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();
        var publisher = provider.GetRequiredService<IPublisher>();

        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);
            var id = Guid.NewGuid();
            await publisher.PublishAsync(new RequeueProbe { Id = id });
            await assert(provider, id);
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

    // The topic and subscription the probe's consumer reads, as FxLink exports them.
    private static (string Topic, string Subscription) ProbeSubscription(IServiceProvider provider)
    {
        var json = provider.GetRequiredService<IServiceBusTopologyExporter>().ToEmulatorConfigJson();
        var topics = JsonDocument.Parse(json).RootElement.GetProperty("UserConfig").GetProperty("Namespaces")[0]
            .GetProperty("Topics").EnumerateArray();
        var topic = topics.Single(t =>
            t.GetProperty("Name").GetString()!.Contains(nameof(RequeueProbe), StringComparison.OrdinalIgnoreCase));
        return (topic.GetProperty("Name").GetString()!,
            topic.GetProperty("Subscriptions")[0].GetProperty("Name").GetString()!);
    }

    [Fact]
    public Task A_message_whose_pipeline_throws_is_delivered_again() =>
        RunAsync(null, async (_, id) =>
        {
            await Polling.WaitUntilAsync(() => RequeueProbeConsumer.Received.Contains(id), TimeSpan.FromSeconds(60),
                pollMs: 200);
            FailFirstDeliveryBehavior.Attempts[id].ShouldBe(2);
        });

    [Fact]
    public Task A_message_that_reaches_its_last_delivery_ends_in_the_dead_letter_queue() =>
        RunAsync(1, async (provider, id) =>
        {
            await Polling.WaitUntilAsync(() => FailFirstDeliveryBehavior.Attempts.ContainsKey(id),
                TimeSpan.FromSeconds(60), pollMs: 200);

            var (topic, subscription) = ProbeSubscription(provider);
            await using var client = new ServiceBusClient(ServiceBusBroker.ConnectionString);
            await using var deadLetters = client.CreateReceiver(topic, subscription,
                new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
            ServiceBusReceivedMessage found = null;
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (found is null && DateTime.UtcNow < deadline)
            {
                foreach (var message in await deadLetters.ReceiveMessagesAsync(10, TimeSpan.FromSeconds(2)))
                {
                    await deadLetters.CompleteMessageAsync(message);
                    if (message.Body.ToString().Contains(id.ToString())) found = message;
                }
            }

            found.ShouldNotBeNull();
            // The abandon carries what failed, which is what the dead-letter queue shows.
            found.ApplicationProperties["x-fault-type"].ShouldBe(typeof(InvalidOperationException).FullName);
            ((string)found.ApplicationProperties["x-fault-message"]).ShouldContain("Simulated infrastructure failure");
            FailFirstDeliveryBehavior.Attempts[id].ShouldBe(1);
            RequeueProbeConsumer.Received.ShouldNotContain(id);
        });
}
