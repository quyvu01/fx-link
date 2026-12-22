using Amazon;
using Amazon.SQS;
using FxLink.Abstractions;
using FxLink.Aws.Sqs.Extensions;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// ReceiveEndpoint names the queue of a consumer. SQS cannot delete an idle queue, so AutoDeleteOnIdle deletes the queue
// of this instance when it stops.
public class SqsReceiveEndpointTests
{
    public sealed record SqsEndpointPing(string Text);

    public sealed class KeptConsumer : IConsumer<SqsEndpointPing>
    {
        public Task ConsumeAsync(IConsumeContext<SqsEndpointPing> context, CancellationToken token = default) =>
            Task.CompletedTask;
    }

    public sealed class TemporaryConsumer : IConsumer<SqsEndpointPing>
    {
        public Task ConsumeAsync(IConsumeContext<SqsEndpointPing> context, CancellationToken token = default) =>
            Task.CompletedTask;
    }

    public sealed class KeptDefinition : ConsumerDefinition<KeptConsumer>
    {
        public override void Configure(IConsumerConfigurator<KeptConsumer> options) =>
            options.ReceiveEndpoint(new Uri("queue:fxlink-endpoint-kept"));
    }

    public sealed class TemporaryDefinition : ConsumerDefinition<TemporaryConsumer>
    {
        public override void Configure(IConsumerConfigurator<TemporaryConsumer> options) =>
            options.ReceiveEndpoint(new Uri("queue:fxlink-endpoint-temporary"), e => e.AutoDeleteOnIdle());
    }

    [Fact]
    public async Task The_queue_of_an_AutoDeleteOnIdle_endpoint_is_deleted_when_the_instance_stops()
    {
        if (!await LocalBrokers.IsReachableAsync("localhost", 4567))
            return; // No local LocalStack container reachable — skipped, not failed.

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(opts =>
        {
            opts.AddSqs(c => c.Region(RegionEndpoint.USEast1, credential =>
            {
                credential.ServiceUrl("http://localhost:4567");
                credential.AccessKeyId("test");
                credential.SecretAccessKey("test");
            }));
            opts.AddConsumer<KeptConsumer>();
            opts.AddConsumer<TemporaryConsumer>();
            opts.AddConsumerDefinition<KeptDefinition>();
            opts.AddConsumerDefinition<TemporaryDefinition>();
        });
        await using var provider = services.BuildServiceProvider();
        using var sqs = new AmazonSQSClient("test", "test",
            new AmazonSQSConfig { ServiceURL = "http://localhost:4567", AuthenticationRegion = "us-east-1" });
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();

        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);
            var queues = (await sqs.ListQueuesAsync("fxlink-endpoint")).QueueUrls.Select(u => u.Split('/')[^1]).ToArray();
            queues.ShouldContain("fxlink-endpoint-kept");
            queues.ShouldContain("fxlink-endpoint-temporary");
            queues.ShouldContain("fxlink-endpoint-temporary-deadletter");
        }
        finally
        {
            await cts.CancelAsync();
            try { await startTask; } catch (OperationCanceledException) { }
            await connector.StopAsync();
        }

        var after = (await sqs.ListQueuesAsync("fxlink-endpoint")).QueueUrls?.Select(u => u.Split('/')[^1]).ToArray() ?? [];
        try
        {
            after.ShouldContain("fxlink-endpoint-kept");
            after.ShouldNotContain("fxlink-endpoint-temporary");
            after.ShouldNotContain("fxlink-endpoint-temporary-deadletter");
        }
        finally
        {
            foreach (var url in (await sqs.ListQueuesAsync("fxlink-endpoint")).QueueUrls ?? [])
                await sqs.DeleteQueueAsync(url);
        }
    }
}
