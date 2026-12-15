using FxLink.Contexts;
using FxLink.Delegates;

namespace FxLink.Abstractions;

public interface IPublisherPipelineBehavior;

public interface IPublisherPipelineBehavior<in TMessage> : IPublisherPipelineBehavior where TMessage : class
{
    Task PublishAsync(IPublishContext<TMessage> context, PublisherHandlerDelegate next,
        CancellationToken token = default);
}