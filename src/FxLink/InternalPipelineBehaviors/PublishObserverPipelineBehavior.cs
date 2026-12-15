using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Delegates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FxLink.InternalPipelineBehaviors;

internal sealed class PublishObserverPipelineBehavior<TMessage>(
    IServiceProvider serviceProvider,
    ILogger<PublishObserverPipelineBehavior<TMessage>> logger = null) :
    IPublisherPipelineBehavior<TMessage> where TMessage : class
{
    public async Task PublishAsync(IPublishContext<TMessage> context, PublisherHandlerDelegate next,
        CancellationToken token = default)
    {
        var observers = serviceProvider.GetServices<IPublishObserver>().ToArray();
        if (observers is { Length: 0 })
        {
            await next.Invoke(token);
            return;
        }

        await NotifyAsync(observers, observer => observer.PrePublishAsync(context, token));
        try
        {
            await next.Invoke(token);
        }
        catch (Exception e)
        {
            await NotifyAsync(observers, observer => observer.PublishFaultAsync(context, e, token));
            throw;
        }

        await NotifyAsync(observers, observer => observer.PostPublishAsync(context, token));
    }

    private async Task NotifyAsync(IPublishObserver[] observers, Func<IPublishObserver, Task> notify)
    {
        foreach (var observer in observers)
        {
            try
            {
                await notify(observer);
            }
            catch (Exception e)
            {
                logger?.LogError(e, "Publish observer {Observer} failed for {MessageType}",
                    observer.GetType().Name, typeof(TMessage).Name);
            }
        }
    }
}