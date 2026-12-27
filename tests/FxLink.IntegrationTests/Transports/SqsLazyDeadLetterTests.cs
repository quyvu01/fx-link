using System.Collections.Concurrent;
using Amazon;
using Amazon.SQS;
using Amazon.SQS.Model;
using FxLink.Abstractions;
using FxLink.Aws.Sqs.Extensions;
using FxLink.Contexts;
using FxLink.Delegates;
using FxLink.Extensions;
using FxLink.IntegrationTests.Support;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// A message received more often than MaxReceiveCount allows is moved to the dead-letter queue of its queue, which is made
// by the first message moved to it. Against the isolated LocalStack container.
[Trait("Broker", "Sqs")]
public class SqsLazyDeadLetterTests
{
    public sealed record SqsDoomed(Guid Id);

    public sealed class DoomedConsumer : IConsumer<SqsDoomed>
    {
        public Task ConsumeAsync(IConsumeContext<SqsDoomed> context, CancellationToken token = default) =>
            Task.CompletedTask;
    }

    public sealed class DoomedDefinition : ConsumerDefinition<DoomedConsumer>
    {
        // A queue of this instance alone, so it goes (with its dead-letter queue) when the instance stops.
        public override void Configure(IConsumerConfigurator<DoomedConsumer> options) =>
            options.ReceiveEndpoint(new Uri("queue:fxlink-lazy-dead-letter"), e => e.AutoDeleteOnIdle());
    }

    // Fails outside the retry of the pipeline, so RequeueOnFailure gives the message back every time.
    public sealed class AlwaysFailBehavior : IConsumerPipelineBehavior<SqsDoomed>
    {
        public static readonly ConcurrentDictionary<Guid, int> Attempts = new();

        public Task ConsumeAsync(IConsumeContext<SqsDoomed> context, ConsumerHandlerDelegate next,
            CancellationToken token = default)
        {
            Attempts.AddOrUpdate(context.Message.Id, 1, (_, n) => n + 1);
            throw new InvalidOperationException("Simulated infrastructure failure");
        }
    }

    private static async Task<string[]> QueueNamesAsync(IAmazonSQS sqs) =>
        ((await sqs.ListQueuesAsync("fxlink-lazy")).QueueUrls ?? []).Select(u => u.Split('/')[^1]).ToArray();

    [Fact]
    public async Task A_message_received_too_often_is_moved_to_a_dead_letter_queue_made_for_it_and_removed_with_the_instance()
    {
        await SqsBroker.EnsureAsync();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(opts =>
        {
            opts.AddConsumer<DoomedConsumer>();
            opts.AddConsumerDefinition<DoomedDefinition>();
            opts.AddConsumerPipelineBehaviors(c => c.Of<AlwaysFailBehavior>());
            opts.AddSqs(c =>
            {
                c.Region(RegionEndpoint.USEast1, credential =>
                {
                    credential.ServiceUrl(SqsBroker.Url);
                    credential.AccessKeyId("test");
                    credential.SecretAccessKey("test");
                });
                c.MaxReceiveCount(2);
                c.RequeueOnFailure(TimeSpan.FromSeconds(1));
            });
        });
        await using var provider = services.BuildServiceProvider();
        using var sqs = new AmazonSQSClient("test", "test",
            new AmazonSQSConfig { ServiceURL = SqsBroker.Url, AuthenticationRegion = "us-east-1" });
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();

        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);
            (await QueueNamesAsync(sqs)).ShouldContain("fxlink-lazy-dead-letter");
            (await QueueNamesAsync(sqs)).ShouldNotContain("fxlink-lazy-dead-letter-deadletter");
            await Task.Delay(500); // the subscription's RawMessageDelivery settles

            var id = Guid.NewGuid();
            await provider.GetRequiredService<IPublisher>().PublishAsync(new SqsDoomed(id));

            // LocalStack long-polls up to 20s per receive, so each delivery is slow.
            await Polling.WaitUntilAsync(() => QueueNamesAsync(sqs).GetAwaiter().GetResult()
                .Contains("fxlink-lazy-dead-letter-deadletter"), TimeSpan.FromSeconds(120), pollMs: 500);

            var deadLetterUrl = (await sqs.GetQueueUrlAsync("fxlink-lazy-dead-letter-deadletter")).QueueUrl;
            ReceiveMessageResponse received = null;
            await Polling.WaitUntilAsync(() =>
            {
                received = sqs.ReceiveMessageAsync(new ReceiveMessageRequest
                {
                    QueueUrl = deadLetterUrl, MessageAttributeNames = ["All"], WaitTimeSeconds = 2
                }).GetAwaiter().GetResult();
                return received.Messages is { Count: > 0 };
            }, TimeSpan.FromSeconds(30), pollMs: 200);

            received.Messages[0].Body.ShouldContain(id.ToString());
            received.Messages[0].MessageAttributes.ContainsKey("MessageType").ShouldBeTrue();
            received.Messages[0].MessageAttributes["x-dead-letter-reason"].StringValue.ShouldContain("Received 3 times");
            AlwaysFailBehavior.Attempts[id].ShouldBe(2); // handled MaxReceiveCount times, not once more
        }
        finally
        {
            await cts.CancelAsync();
            try { await startTask; } catch (OperationCanceledException) { }
            await connector.StopAsync();
        }

        var after = await QueueNamesAsync(sqs);
        try
        {
            after.ShouldNotContain("fxlink-lazy-dead-letter");
            after.ShouldNotContain("fxlink-lazy-dead-letter-deadletter");
        }
        finally
        {
            foreach (var url in (await sqs.ListQueuesAsync("fxlink-lazy")).QueueUrls ?? [])
                await sqs.DeleteQueueAsync(url);
        }
    }
}
