using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Delegates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FxLink.InternalPipelineBehaviors;

internal sealed class ConsumeObserverPipelineBehavior<TMessage>(
    IServiceProvider serviceProvider,
    ILogger<ConsumeObserverPipelineBehavior<TMessage>> logger = null)
    : IConsumerPipelineBehavior<TMessage>
    where TMessage : class
{
    public async Task ConsumeAsync(IConsumeContext<TMessage> context, ConsumerHandlerDelegate next,
        CancellationToken token = default)
    {
        var observers = serviceProvider.GetServices<IConsumeObserver>().ToArray();
        if (observers.Length == 0)
        {
            await next.Invoke(token);
            return;
        }

        await NotifyAsync(observers, observer => observer.PreConsumeAsync(context, token));
        try
        {
            await next.Invoke(token);
        }
        catch (Exception e)
        {
            await NotifyAsync(observers, observer => observer.ConsumeFaultAsync(context, e, token));
            throw;
        }

        // Outside the try: a message that was consumed must never be reported, or retried, as a fault.
        await NotifyAsync(observers, observer => observer.PostConsumeAsync(context, token));
    }

    // An observer only watches, so its failure must not change the outcome of the consume or skip the others.
    // One at a time: observers are scoped and may share a DbContext, which does not allow concurrent use.
    private async Task NotifyAsync(IConsumeObserver[] observers, Func<IConsumeObserver, Task> notify)
    {
        foreach (var observer in observers)
        {
            try
            {
                await notify(observer);
            }
            catch (Exception e)
            {
                logger?.LogError(e, "Consume observer {Observer} failed for {MessageType}",
                    observer.GetType().Name, typeof(TMessage).Name);
            }
        }
    }
}