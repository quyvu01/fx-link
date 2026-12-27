using FxLink.RabbitMq.Entities;
using RabbitMQ.Client;

namespace FxLink.RabbitMq.Abstractions;

internal interface IRabbitMqClient
{
    Task PublishMessageAsync(MessagePublisher message, CancellationToken token = default);
    Task EnsureExchangeAsync(string exchangeName, CancellationToken token = default);
    Task DeclareExchangeAsync(string exchangeName, CancellationToken token = default);

    /// <summary>
    /// Runs <paramref name="declare"/> against the broker once per <paramref name="key"/>, the first time something
    /// needs what it declares, and again after a failure or a reconnect.
    /// </summary>
    Task EnsureTopologyAsync(string key, Func<IChannel, CancellationToken, Task> declare,
        CancellationToken token = default);

    /// <summary>
    /// Declares what the consumers of this process keep for an exchange of retries or of dead letters (that exchange,
    /// the queue behind it and their binding) before the first message is published to it.
    /// </summary>
    Task EnsureDeliveryTopologyAsync(string exchangeName, CancellationToken token = default);

    string ReplyQueueName { get; }
}