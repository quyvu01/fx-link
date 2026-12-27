using FxLink.Abstractions;
using FxLink.Azure.ServiceBus.Extensions;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// Against the Azure Service Bus emulator (see ServiceBusBroker). Same shape as NatsLifecycleTests: a server that is
// stopped and started again several times keeps answering requests, here through the session queue the replies of
// Service Bus travel on.
[Trait("Broker", "ServiceBus")]
public class ServiceBusLifecycleTests
{
    private static ServiceProvider BuildProvider()
    {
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
                c.AutoProvision(false);
            });
        });
        return services.BuildServiceProvider();
    }

    private static async Task<EchoResponse> RequestWithRetryAsync(IRequester<EchoRequest> requester, string value,
        TimeSpan overallTimeout)
    {
        var deadline = DateTime.UtcNow + overallTimeout;
        Exception last = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var response = await requester.RequestAsync<EchoResponse>(new EchoRequest { Value = value },
                    c => c.Timeout = TimeSpan.FromSeconds(5));
                return response.Message;
            }
            catch (Exception ex)
            {
                last = ex;
                await Task.Delay(200);
            }
        }

        throw new TimeoutException($"Request never succeeded within {overallTimeout}.", last);
    }

    private static async Task AwaitCancellationAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
        }
    }

    [Fact]
    public async Task A_server_can_be_stopped_and_started_again_several_times()
    {
        await ServiceBusBroker.EnsureAsync();
        await using var provider = BuildProvider();
        await ServiceBusBroker.ProvisionAsync(provider);
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();
        var requester = provider.GetRequiredService<IRequester<EchoRequest>>();

        for (var round = 1; round <= 3; round++)
        {
            using var cts = new CancellationTokenSource();
            var startTask = connector.StartAsync(cts.Token);
            await connector.WaitUntilReadyAsync(startTask);

            var response = await RequestWithRetryAsync(requester, $"round-{round}", TimeSpan.FromSeconds(30));
            response.Value.ShouldBe($"round-{round}");

            await cts.CancelAsync();
            await connector.StopAsync();
            await AwaitCancellationAsync(startTask);
        }
    }
}
