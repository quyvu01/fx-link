using System.Diagnostics.CodeAnalysis;
using FxLink.Abstractions;

namespace FxLink.Registries;

public interface IConsumerConfigurator
{
    void UseMessageRetry([NotNull] Action<IMessageRetryPolicy> options);
    void UseMessageRetry<TMessage>([NotNull] Action<IMessageRetryPolicy> options) where TMessage : class;
    void UseBatching<TMessage>([NotNull] Action<IMessageBatchOption<TMessage>> options) where TMessage : class;

    /// <summary>
    /// Makes this consumer receive the <typeparamref name="TMessage"/> messages addressed to <paramref name="destination"/>
    /// (for a routing slip event, the Uri the slip subscribed with). A message that names a destination goes only to the
    /// consumers configured for it; a consumer with no destination receives the messages that name none.
    /// </summary>
    void Destination<TMessage>([NotNull] Uri destination) where TMessage : class;
}

public interface IConsumerConfigurator<TConsumer> : IConsumerConfigurator
    where TConsumer : IConsumer;