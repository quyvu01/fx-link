using FxLink.Abstractions;
using FxLink.Azure.ServiceBus.Abstractions;
using FxLink.Azure.ServiceBus.Extensions;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.Azure.ServiceBus.Tests;

// There is no Service Bus emulator to run a publish against, so this reads what the connector hands to the client:
// the headers that become application properties, and the correlation id that becomes a property of its own.
public class ServiceBusMessageHeadersTests
{
    public sealed class Ping
    {
        public string Value { get; init; }
    }

    private sealed class SendContext : IContext
    {
        public Guid MessageId { get; } = Guid.NewGuid();
        public Guid CorrelationId { get; } = Guid.NewGuid();
        public IHeaders Headers { get; } = new HeaderBag();
        public DateTime? SentTime { get; } = DateTime.UtcNow;
        public IHostInfo HostInfo => null;
    }

    private sealed class RecordingClient : IServiceBusMessagingClient
    {
        public OutgoingOptions Options;
        public string MessageTypeName;

        public string GetTopicName(Type messageType, string destination = null) => "topic";
        public ValueTask EnsureTopicAsync(string topic, CancellationToken token = default) => default;
        public Task<bool> HasSubscriptionsAsync(string topic, CancellationToken token = default) => Task.FromResult(true);

        public Task PublishAsync(string topic, string messageBody, string messageTypeName, OutgoingOptions options = default,
            CancellationToken token = default)
        {
            Options = options;
            MessageTypeName = messageTypeName;
            return Task.CompletedTask;
        }

        public Task PublishReplyAsync(string replyQueue, string sessionId, string messageBody, string messageTypeName,
            IReadOnlyDictionary<string, string> headers = null, CancellationToken token = default) =>
            Task.CompletedTask;

        public string ReplyQueueName => "reply";
        public string ReplySessionId => "session";
    }

    [Fact]
    public async Task A_publish_hands_the_client_its_ids_its_exposed_headers_and_its_correlation_id()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(o =>
        {
            o.AddServiceBus(bus => bus.ConnectionString("Endpoint=sb://localhost;SharedAccessKeyName=k;SharedAccessKey=v"));
        });
        var client = new RecordingClient();
        services.AddSingleton<IServiceBusMessagingClient>(client);
        await using var provider = services.BuildServiceProvider();

        var context = new SendContext();
        context.Headers.Set("tenant", "acme");
        await provider.GetRequiredService<IClientConnector<Ping>>().SendAsync(new Ping { Value = "x" }, context);

        client.Options.CorrelationId.ShouldBe(context.CorrelationId);
        client.Options.MessageId.ShouldBe(context.MessageId);
        var headers = client.Options.Headers;
        headers[MessagingConstants.Headers.MessageIdKey].ShouldBe(context.MessageId.ToString("D"));
        headers[MessagingConstants.Headers.CorrelationIdKey].ShouldBe(context.CorrelationId.ToString("D"));
        headers["tenant"].ShouldBe("acme");
    }
}
