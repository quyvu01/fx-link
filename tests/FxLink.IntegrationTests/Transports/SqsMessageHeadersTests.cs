using Amazon;
using Amazon.SimpleNotificationService;
using Amazon.SQS;
using Amazon.SQS.Model;
using FxLink.Abstractions;
using FxLink.Aws.Sqs.Extensions;
using FxLink.Aws.Sqs.Registries;
using FxLink.Configurators;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// What a reader of the SQS message that doesn't use FxLink sees: its message attributes, not the body. A queue of our
// own is subscribed to the message's topic, next to the consumer's.
[Trait("Broker", "Sqs")]
public class SqsMessageHeadersTests
{
    private static async Task<IReadOnlyDictionary<string, MessageAttributeValue>> PublishAndReadAsync(
        Action<ISqsConfigurator> configure, Action<FxLink.Contexts.IPublishContext> publish)
    {
        await SqsBroker.EnsureAsync();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(o =>
        {
            o.AddConsumer<RequeueProbeConsumer>();
            o.AddSqs(c =>
            {
                c.Region(RegionEndpoint.USEast1, credential =>
                {
                    credential.ServiceUrl(SqsBroker.Url);
                    credential.AccessKeyId("test");
                    credential.SecretAccessKey("test");
                });
                configure?.Invoke(c);
            });
        });
        await using var provider = services.BuildServiceProvider();
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();
        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);

            using var sns = new AmazonSimpleNotificationServiceClient("test", "test",
                new AmazonSimpleNotificationServiceConfig { ServiceURL = SqsBroker.Url });
            using var sqs = new AmazonSQSClient("test", "test", new AmazonSQSConfig { ServiceURL = SqsBroker.Url });
            var topic = (await sns.ListTopicsAsync()).Topics
                .First(t => t.TopicArn.EndsWith("requeueprobe", StringComparison.OrdinalIgnoreCase)).TopicArn;
            var queueUrl = (await sqs.CreateQueueAsync($"headers-{Guid.NewGuid():N}")).QueueUrl;
            var queueArn = (await sqs.GetQueueAttributesAsync(queueUrl, ["QueueArn"])).Attributes["QueueArn"];
            await sns.SubscribeAsync(new Amazon.SimpleNotificationService.Model.SubscribeRequest
            {
                TopicArn = topic, Protocol = "sqs", Endpoint = queueArn,
                Attributes = new Dictionary<string, string> { ["RawMessageDelivery"] = "true" }
            });

            await using (var scope = provider.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<IPublisher>()
                    .PublishAsync(new RequeueProbe { Id = Guid.NewGuid() }, publish);

            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                var received = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
                {
                    QueueUrl = queueUrl, MessageAttributeNames = ["All"], WaitTimeSeconds = 5
                });
                if (received.Messages is { Count: > 0 } messages) return messages[0].MessageAttributes;
            }

            throw new TimeoutException("The message never reached the queue of the test.");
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

        var attributes = await PublishAndReadAsync(null, c =>
        {
            c.Headers.Set("tenant", "acme");
            messageId = c.MessageId;
        });

        attributes[MessagingConstants.Headers.MessageIdKey].StringValue.ShouldBe(messageId.ToString("D"));
        attributes.ContainsKey(MessagingConstants.Headers.CorrelationIdKey).ShouldBeTrue();
        attributes["tenant"].StringValue.ShouldBe("acme");
        attributes.ContainsKey("MessageType").ShouldBeTrue();
    }

    [Fact]
    public async Task A_message_with_more_headers_than_a_queue_allows_is_still_sent_with_ten_attributes()
    {
        var attributes = await PublishAndReadAsync(null, c =>
        {
            for (var i = 0; i < 15; i++) c.Headers.Set($"extra-{i:D2}", "value");
        });

        attributes.Count.ShouldBe(10);
        attributes.ContainsKey("MessageType").ShouldBeTrue();
    }

    [Fact]
    public async Task A_header_the_application_does_not_allow_is_left_out()
    {
        var attributes = await PublishAndReadAsync(c => c.AllowTransportHeader((name, _) => name != "secret"), c =>
        {
            c.Headers.Set("tenant", "acme");
            c.Headers.Set("secret", "hunter2");
        });

        attributes["tenant"].StringValue.ShouldBe("acme");
        attributes.ContainsKey("secret").ShouldBeFalse();
    }

    [Fact]
    public async Task A_header_whose_name_sqs_refuses_does_not_fail_the_publish()
    {
        var attributes = await PublishAndReadAsync(null, c =>
        {
            c.Headers.Set("has space", "x");
            c.Headers.Set("aws.reserved", "x");
            c.Headers.Set("tenant", "acme");
        });

        attributes["tenant"].StringValue.ShouldBe("acme");
        attributes.ContainsKey("has space").ShouldBeFalse();
        attributes.ContainsKey("aws.reserved").ShouldBeFalse();
    }
}
