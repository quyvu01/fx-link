using System.Collections.Concurrent;
using Amazon;
using Amazon.SQS;
using FxLink.Abstractions;
using FxLink.Aws.Sqs.Extensions;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// A handler that runs longer than the visibility timeout of its queue must keep its message: SQS would otherwise hand
// it to the next receive while the first handler is still working on it. Against the isolated LocalStack container.
[Trait("Broker", "Sqs")]
public class SqsVisibilityRenewalTests
{
    public sealed class SlowJob
    {
        public Guid Id { get; init; }
    }

    public sealed class SlowJobConsumer : IConsumer<SlowJob>
    {
        public static readonly ConcurrentDictionary<Guid, int> Deliveries = new();
        public static readonly ConcurrentDictionary<Guid, bool> Finished = new();

        public async Task ConsumeAsync(IConsumeContext<SlowJob> context, CancellationToken token = default)
        {
            Deliveries.AddOrUpdate(context.Message.Id, 1, (_, count) => count + 1);
            // Three times what the queue gives a handler.
            await Task.Delay(TimeSpan.FromSeconds(9), token);
            Finished[context.Message.Id] = true;
        }
    }

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(o =>
        {
            o.AddConsumer<SlowJobConsumer>();
            o.AddSqs(c => c.Region(RegionEndpoint.USEast1, credential =>
            {
                credential.ServiceUrl(SqsBroker.Url);
                credential.AccessKeyId("test");
                credential.SecretAccessKey("test");
            }));
        });
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task A_handler_that_outlasts_the_visibility_timeout_is_not_given_its_message_twice()
    {
        await SqsBroker.EnsureAsync();

        // Two instances of the same service read the queue: the second is whoever the message goes to when the first
        // lets go of it, since one instance reads nothing more while it handles a batch.
        await using var provider = BuildProvider();
        await using var other = BuildProvider();

        // The queue exists before FxLink starts, with a short visibility timeout: FxLink does not change what it finds.
        using var sqs = new AmazonSQSClient("test", "test",
            new AmazonSQSConfig { ServiceURL = SqsBroker.Url, AuthenticationRegion = "us-east-1" });
        // Another test that registers every consumer of this assembly may have created it already, with the default.
        var queueName = typeof(SlowJobConsumer).GetQueueName();
        try
        {
            await sqs.DeleteQueueAsync((await sqs.GetQueueUrlAsync(queueName)).QueueUrl);
        }
        catch (Amazon.SQS.Model.QueueDoesNotExistException)
        {
        }

        await sqs.CreateQueueAsync(new Amazon.SQS.Model.CreateQueueRequest
        {
            QueueName = queueName,
            Attributes = new Dictionary<string, string> { ["VisibilityTimeout"] = "3" }
        });

        var connector = provider.GetRequiredService<IMessageBrokerConnector>();
        var otherConnector = other.GetRequiredService<IMessageBrokerConnector>();
        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        var otherStartTask = otherConnector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);
            await otherConnector.WaitUntilReadyAsync(otherStartTask);
            await Task.Delay(500);

            var id = Guid.NewGuid();
            await provider.GetRequiredService<IPublisher>().PublishAsync(new SlowJob { Id = id });

            await Polling.WaitUntilAsync(() => SlowJobConsumer.Finished.ContainsKey(id), TimeSpan.FromSeconds(90),
                pollMs: 200);
            await Task.Delay(TimeSpan.FromSeconds(8)); // a second delivery would have started by now
            SlowJobConsumer.Deliveries[id].ShouldBe(1);
        }
        finally
        {
            await cts.CancelAsync();
            try
            {
                await connector.StopAsync();
                await otherConnector.StopAsync();
                await startTask;
                await otherStartTask;
            }
            catch
            {
            }
        }
    }
}
