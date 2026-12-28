using System.Text;
using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.RabbitMq.Abstractions;
using FxLink.RabbitMq.Entities;
using FxLink.RabbitMq.Extensions;
using FxLink.Statics;
using FxLink.Telemetry;
using FxLink.Wrappers;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client.Events;

namespace FxLink.RabbitMq.Implementations;

internal abstract class AbstractRabbitMqConnector
{
    public abstract Task ProcessMessageReceivedAsync(BasicDeliverEventArgs args, Type consumerType);
    public abstract Task ProcessResponseMessageAsync(BasicDeliverEventArgs args);
}

internal class RabbitMqClientConnector<TMessage>(
    IRabbitMqClient client,
    IServiceProvider serviceProvider) :
    AbstractRabbitMqConnector, IClientConnector<TMessage> where TMessage : class
{
    private readonly IDelayMessageProvider _delayMessageProvider = serviceProvider.GetService<IDelayMessageProvider>();
    private readonly ITransportHeaderBuilder _headerBuilder = serviceProvider.GetService<ITransportHeaderBuilder>();

    public async Task SendAsync(TMessage message, IContext context, CancellationToken token = default)
    {
        SendScope.Report(FxLinkTelemetry.Systems.RabbitMq, GetExchangeName());
        var deliveryKind = context.Headers.Get<string>(MessagingConstants.Headers.DeliveryKindKey);
        var delay = (context as IPublishContext)?.DelayTime;

        if (deliveryKind == MessagingConstants.DeliveryKinds.Delay)
        {
            if (_delayMessageProvider is null)
                throw new InvalidOperationException(
                    $"Cannot send a delayed {typeof(TMessage).Name}: no IDelayMessageProvider is registered. " +
                    "Call IConfigurator.UseRabbitMqDelayScheduler() (or register a custom IDelayMessageProvider) " +
                    "before publishing delayed messages.");
            await _delayMessageProvider.PublishDelayedAsync(message, context,
                (long)(delay ?? TimeSpan.Zero).TotalMilliseconds, token);
            return;
        }

        var props = RabbitMqMessageProperties.Create(context, typeof(TMessage).AssemblyQualifiedName,
            _headerBuilder);
        switch (context)
        {
            case IRequestContext requestContext:
            {
                props.ReplyTo = client.ReplyQueueName;
                if (requestContext.TimeToLive is { } ttl) props.Expiration = ((long)ttl.TotalMilliseconds).ToString();
                break;
            }
            // The response leg previously got no Expiration at all — a response could sit in the
            // reply queue indefinitely even after the requester already timed out. TimeToLive here
            // is carried forward from the originating request (see ResponseContext), so the reply
            // expires under the same wire-level budget the request itself was published with.
            case IResponseContext { TimeToLive: { } ttl }:
                props.Expiration = ((long)ttl.TotalMilliseconds).ToString();
                break;
            case IPublishContext
                when deliveryKind == MessagingConstants.DeliveryKinds.Retry && delay is { } retryDelay:
                props.Expiration = ((long)retryDelay.TotalMilliseconds).ToString();
                break;
            case IPublishContext publisherContext:
            {
                if (publisherContext.TimeToLive is { } ttl)
                    props.Expiration = ((long)ttl.TotalMilliseconds).ToString();
                break;
            }
        }

        var envelope = new Envelope<TMessage>(message, context);
        var serializedMessage = JsonSerializer.Serialize(envelope, MessagingConstants.JsonSerializerOptions);
        var messageBytes = Encoding.UTF8.GetBytes(serializedMessage);
        var routingKey = string.Empty;
        if (context is IResponseContext responseContext)
            routingKey = responseContext.Headers.Get<string>(MessagingConstants.Headers.ReplyToKey);

        var exchangeName = GetExchangeName(context, deliveryKind, message);
        // A plain publish makes sure the exchange exists. A request still fails fast when nobody serves it, and replies
        // use the default exchange. A retry or a dead letter is the consumer's own: it declares what they need now,
        // the first time one is published.
        if (context is IPublishContext)
            if (deliveryKind is MessagingConstants.DeliveryKinds.Retry or MessagingConstants.DeliveryKinds.DeadLetter)
                await client.EnsureDeliveryTopologyAsync(exchangeName, token);
            else
                await client.EnsureExchangeAsync(exchangeName, token);
        await client.PublishMessageAsync(new MessagePublisher(exchangeName, routingKey, props, messageBytes), token);
    }

    private string GetExchangeName(IContext context, string deliveryKind, TMessage message)
    {
        if (context is IResponseContext) return string.Empty;
        var exchangeName = GetExchangeName().WithDestination(DestinationName.Of(message));
        return deliveryKind switch
        {
            MessagingConstants.DeliveryKinds.Retry => exchangeName.GetRetryExchangeName(),
            MessagingConstants.DeliveryKinds.DeadLetter => exchangeName.GetDeadLetterExchangeName(),
            _ => exchangeName
        };
    }

    public override async Task ProcessMessageReceivedAsync(BasicDeliverEventArgs args, Type consumerType)
    {
        var bodyAsJson = Encoding.UTF8.GetString(args.Body.Span);
        var messageDefinition = serviceProvider.GetService<IMessageDefinition<TMessage>>();

        var envelope = (messageDefinition is { MessageConfigurator.IsRawJsonSerializer : true }) switch
        {
            false => JsonSerializer.Deserialize<ConsumerContextEnvelope<TMessage>>(bodyAsJson,
                MessagingConstants.JsonSerializerOptions),
            _ => new ConsumerContextEnvelope<TMessage>
            {
                Message = JsonSerializer.Deserialize<TMessage>(bodyAsJson,
                    messageDefinition.MessageConfigurator.RawJsonSerializerOptions),
                Context = new ConsumerContextSerializable
                {
                    MessageId = Id.New(),
                    CorrelationId = Id.New(),
                    Headers = new HeaderBag(),
                    SentTime = DateTime.UtcNow,
                    HostInfo = null,
                    TimeToLive = null
                }
            }
        };

        if (envelope is null) return;

        using var scope = serviceProvider.CreateScope();
        var serverConnector = scope.ServiceProvider.GetRequiredService<IConsumerConnector<TMessage>>();
        var headers = envelope.Context.Headers;
        if (args.BasicProperties.ReplyTo is { Length: > 0 } replyTo)
            headers.Set(MessagingConstants.Headers.ReplyToKey, replyTo);
        var consumerContext = new ConsumeContext<TMessage>(envelope.Message, headers, envelope.Context.CorrelationId,
            envelope.Context.RequesterId, envelope.Context.SentTime, envelope.Context.HostInfo,
            envelope.Context.TimeToLive, envelope.Context.MessageId);
        consumerContext.SetPayload(new TransportInfo(FxLinkTelemetry.Systems.RabbitMq, GetExchangeName()));
        await serverConnector.ConsumeAsync(consumerContext, consumerType, args.CancellationToken);
    }

    // RabbitMqClient only picks this connector for a Result<TResponse> some request in this process waits on
    // (IInMemoryResponseSetter.ResolveResultType), so TMessage itself is the response's wire type.
    private static readonly Type ResponseDispatcherType =
        typeof(TMessage).IsGenericType && typeof(TMessage).GetGenericTypeDefinition() == typeof(Result<>)
            ? typeof(IWireResultDispatcher<>).MakeGenericType(typeof(TMessage).GetGenericArguments()[0])
            : null;

    public override Task ProcessResponseMessageAsync(BasicDeliverEventArgs args)
    {
        if (ResponseDispatcherType is not { } serviceType) return Task.CompletedTask;
        var jsonBody = Encoding.UTF8.GetString(args.Body.Span);
        var wireResultDispatcher = (IWireResultDispatcher)serviceProvider.GetRequiredService(serviceType);
        wireResultDispatcher.SetResult(jsonBody, args.CancellationToken);
        return Task.CompletedTask;
    }

    private string GetExchangeName()
    {
        var messageDefinition = serviceProvider.GetService<IMessageDefinition<TMessage>>();
        return messageDefinition is not IMessageDefinition definition
            ? typeof(TMessage).GetExchangeName()
            : definition.MessageConfigurator.GetName();
    }
}