using FxLink.Abstractions;
using FxLink.Extensions;
using FxLink.IntegrationTests.Support;
using FxLink.RabbitMq.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

public class RabbitMqPublishWithoutConsumerTests
{
    public sealed record NobodyConsumesThis(string Value);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Publishing_a_message_nobody_consumes_does_not_fail(bool confirms)
    {
        if (!await LocalBrokers.IsReachableAsync("localhost", 5672))
            return; // No local RabbitMQ container reachable — skipped, not failed.

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(o => o.AddRabbitMq(c =>
        {
            c.Host("localhost", "/");
            c.Durable(true);
            c.PublisherConfirms(confirms);
        }));
        await using var provider = services.BuildServiceProvider();
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();

        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);
            await using var scope = provider.CreateAsyncScope();
            var publisher = scope.ServiceProvider.GetRequiredService<IPublisher>();

            // More than once: the failure used to close the publish channel as well.
            for (var i = 0; i < 3; i++)
                await Should.NotThrowAsync(publisher.PublishAsync(new NobodyConsumesThis("x")));
        }
        finally
        {
            await cts.CancelAsync();
            await connector.StopAsync();
        }
    }
}
