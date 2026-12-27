using RabbitMQ.Client;

namespace FxLink.RabbitMq.Abstractions;

/// <summary>
/// Optional capability an <see cref="FxLink.Abstractions.IDelayMessageProvider"/> implementation can
/// also provide when it needs RabbitMQ broker topology (exchanges/bindings) declared. It is declared by the
/// first delayed publish to an exchange, by whoever publishes, so it can only depend on that exchange, not on the
/// queues of the consumers behind it. Non-RabbitMQ providers (Quartz, Hangfire, Redis, ...) simply don't implement this.
/// </summary>
internal interface IRabbitMqDelayTopology
{
    Task DeclareTopologyAsync(IChannel channel, string exchangeName, CancellationToken cancellationToken = default);
}
