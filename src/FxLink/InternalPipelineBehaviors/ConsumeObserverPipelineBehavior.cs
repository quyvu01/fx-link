using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Delegates;
using Microsoft.Extensions.DependencyInjection;

namespace FxLink.InternalPipelineBehaviors;

internal sealed class ConsumeObserverPipelineBehavior<TMessage>(IServiceProvider serviceProvider)
    : IConsumerPipelineBehavior<TMessage>
    where TMessage : class
{
    public async Task ConsumeAsync(IConsumeContext<TMessage> context, ConsumerHandlerDelegate next,
        CancellationToken token = default)
    {
        var consumeObserver = serviceProvider.GetService<IConsumeObserver>();
        if (consumeObserver is null)
        {
            await next.Invoke(token);
            return;
        }

        try
        {
            await consumeObserver.PreConsumeAsync(context, token);
            await next.Invoke(token);
            await consumeObserver.PostConsumeAsync(context, token);
        }
        catch (Exception e)
        {
            await consumeObserver.ConsumeFaultAsync(context, e, token);
            throw;
        }
    }
}