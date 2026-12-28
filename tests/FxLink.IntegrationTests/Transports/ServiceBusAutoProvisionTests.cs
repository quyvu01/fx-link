using FxLink.Abstractions;
using FxLink.Azure.ServiceBus.Extensions;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// Against the Azure Service Bus emulator (see ServiceBusBroker). The emulator serves its administration API on a port
// of its own, so AutoProvision only reaches it when AdministrationConnectionString says where: FxLink then creates the
// topics, subscriptions and the reply queue itself, with nothing provisioned beforehand.
[Trait("Broker", "ServiceBus")]
public class ServiceBusAutoProvisionTests
{
    [Fact]
    public async Task AutoProvision_creates_what_it_needs_through_the_administration_connection_string()
    {
        await ServiceBusBroker.EnsureAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(opts =>
        {
            opts.AddConsumersFromAssemblies(typeof(EchoConsumer).Assembly);
            opts.AddConsumerDefinitionsFromAssemblies(typeof(EchoConsumer).Assembly);
            opts.AddMessageDefinitionsFromAssemblies(typeof(EchoConsumer).Assembly);
            opts.AddServiceBus(c =>
            {
                c.ConnectionString(ServiceBusBroker.ConnectionString);
                c.AdministrationConnectionString(ServiceBusBroker.AdministrationConnectionString);
                c.AutoProvision(true);
            });
        });
        await using var provider = services.BuildServiceProvider();
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();
        var requester = provider.GetRequiredService<IRequester<EchoRequest>>();

        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        // The emulator creates entities slowly, so the 30 seconds the other tests wait are not always enough here.
        await connector.WaitUntilReadyAsync(startTask, TimeSpan.FromSeconds(120));

        var response = await requester.RequestAsync<EchoResponse>(new EchoRequest { Value = "auto" },
            c => c.Timeout = TimeSpan.FromSeconds(20));
        response.Message.Value.ShouldBe("auto");

        await cts.CancelAsync();
        await connector.StopAsync();
        try
        {
            await startTask;
        }
        catch (OperationCanceledException)
        {
        }
    }
}
