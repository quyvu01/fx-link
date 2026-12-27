using System.Text;
using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.RabbitMq.Abstractions;
using FxLink.RabbitMq.Entities;
using FxLink.RabbitMq.Extensions;
using FxLink.RabbitMq.Registries;
using FxLink.Statics;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;

namespace FxLink.RabbitMq.Implementations;

/// <summary>
/// Default IDelayMessageProvider for FxLink.RabbitMq, backed by the RabbitMQ
/// delayed-message-exchange plugin. Registered via IConfigurator.UseRabbitMqDelayScheduler().
/// </summary>
internal sealed class RabbitMqDelayMessageProvider(IRabbitMqClient client, IServiceProvider serviceProvider) :
    IDelayMessageProvider, IRabbitMqDelayTopology
{
    private const string DelayedMessageExchangeType = "x-delayed-message";

    // The delay exchange hands what it releases to the exchange of the message, which hands it to every queue bound
    // there, so whoever publishes a delayed message can declare it knowing only that exchange.
    public async Task DeclareTopologyAsync(IChannel channel, string exchangeName,
        CancellationToken cancellationToken = default)
    {
        var durable = serviceProvider.GetRequiredService<IRabbitMqConfiguration>().Durable;
        var delayExchange = exchangeName.GetDelayExchangeName();
        await channel.ExchangeDeclareAsync(exchangeName, ExchangeType.Fanout, durable: durable,
            cancellationToken: cancellationToken);
        await channel.ExchangeDeclareAsync(delayExchange, DelayedMessageExchangeType, durable: durable,
            arguments: new Dictionary<string, object> { ["x-delayed-type"] = ExchangeType.Fanout },
            cancellationToken: cancellationToken);
        await channel.ExchangeBindAsync(exchangeName, delayExchange, string.Empty,
            cancellationToken: cancellationToken);
    }

    public async Task PublishDelayedAsync<TMessage>(TMessage message, IContext context, long delayInMs,
        CancellationToken cancellationToken = default) where TMessage : class
    {
        var props = RabbitMqMessageProperties.Create(context, typeof(TMessage).AssemblyQualifiedName,
            serviceProvider.GetService<ITransportHeaderBuilder>(),
            new Dictionary<string, object> { ["x-delay"] = delayInMs });

        var routingKey = string.Empty;
        if (context is IResponseContext responseContext)
            routingKey = responseContext.Headers.Get<string>(MessagingConstants.Headers.ReplyToKey);

        var envelope = new Envelope<TMessage>(message, context);
        var serializedMessage = JsonSerializer.Serialize(envelope, MessagingConstants.JsonSerializerOptions);
        var messageBytes = Encoding.UTF8.GetBytes(serializedMessage);
        var exchangeName = GetExchangeName(typeof(TMessage)).WithDestination(DestinationName.Of(message));
        var delayExchange = exchangeName.GetDelayExchangeName();
        await client.EnsureTopologyAsync($"delay:{delayExchange}",
            (channel, token) => DeclareTopologyAsync(channel, exchangeName, token), cancellationToken);
        // mandatory: false — the delayed-message-exchange plugin always reports NO_ROUTE for a
        // delayed publish (routing only happens after the delay elapses), even when the message
        // is delivered correctly. See MessagePublisher.Mandatory for details.
        await client.PublishMessageAsync(
            new MessagePublisher(delayExchange, routingKey, props, messageBytes, Mandatory: false),
            cancellationToken);
    }

    private string GetExchangeName(Type messageType)
    {
        var definition = serviceProvider.GetService(typeof(IMessageDefinition<>).MakeGenericType(messageType));
        return definition is not IMessageDefinition messageDefinition
            ? messageType.GetExchangeName()
            : messageDefinition.MessageConfigurator.GetName();
    }
}