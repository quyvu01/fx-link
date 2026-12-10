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
using FxLink.Wrappers;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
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

    public async Task SendAsync(TMessage message, IContext context, CancellationToken token = default)
    {
        var deliveryKind = context.Headers.Get<string>(DistributedConfigurators.Headers.DeliveryKindKey);
        var delay = (context as IPublishContext)?.DelayTime;

        if (deliveryKind == DistributedConfigurators.DeliveryKinds.Delay)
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

        var props = new BasicProperties
        {
            CorrelationId = context.CorrelationId.ToString(),
            Headers = new Dictionary<string, object>
                { [DistributedConfigurators.Headers.MessageTypeKey] = typeof(TMessage).AssemblyQualifiedName }
        };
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
                when deliveryKind == DistributedConfigurators.DeliveryKinds.Retry && delay is { } retryDelay:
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
        var serializedMessage = JsonSerializer.Serialize(envelope, DistributedConfigurators.JsonSerializerOptions);
        var messageBytes = Encoding.UTF8.GetBytes(serializedMessage);
        var routingKey = string.Empty;
        if (context is IResponseContext responseContext)
            routingKey = responseContext.Headers.Get<string>(DistributedConfigurators.Headers.ReplyToKey);

        var exchangeName = GetExchangeName(context, deliveryKind);
        // Plain publishes only. A request still fails fast when nobody serves it, replies use the default
        // exchange, and retry/dead-letter exchanges are declared with the consumer that owns them.
        if (context is IPublishContext && deliveryKind is not (DistributedConfigurators.DeliveryKinds.Retry
                or DistributedConfigurators.DeliveryKinds.DeadLetter))
            await client.EnsureExchangeAsync(exchangeName, token);
        await client.PublishMessageAsync(new MessagePublisher(exchangeName, routingKey, props, messageBytes), token);
    }

    private string GetExchangeName(IContext context, string deliveryKind)
    {
        if (context is IResponseContext) return string.Empty;
        var exchangeName = GetExchangeName();
        return deliveryKind switch
        {
            DistributedConfigurators.DeliveryKinds.Retry => exchangeName.GetRetryExchangeName(),
            DistributedConfigurators.DeliveryKinds.DeadLetter => exchangeName.GetDeadLetterExchangeName(),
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
                DistributedConfigurators.JsonSerializerOptions),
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
            headers.Set(DistributedConfigurators.Headers.ReplyToKey, replyTo);
        var consumerContext = new ConsumeContext<TMessage>(envelope.Message, headers, envelope.Context.CorrelationId,
            envelope.Context.RequesterId, envelope.Context.SentTime, envelope.Context.HostInfo,
            envelope.Context.TimeToLive, envelope.Context.MessageId);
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