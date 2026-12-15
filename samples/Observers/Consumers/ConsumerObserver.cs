using FxLink.Abstractions;
using FxLink.Contexts;

namespace Observers.Consumers;

public sealed class ConsumerObserver(ILogger<ConsumerObserver> logger) : IConsumeObserver
{
    public Task PreConsumeAsync<T>(IConsumeContext<T> context, CancellationToken token = default) where T : class
    {
        logger.LogInformation("[ConsumeObserver] Pre  {Message}", typeof(T).Name);
        return Task.CompletedTask;
    }

    public Task PostConsumeAsync<T>(IConsumeContext<T> context, CancellationToken token = default) where T : class
    {
        logger.LogInformation("[ConsumeObserver] Post {Message}", typeof(T).Name);
        return Task.CompletedTask;
    }

    public Task ConsumeFaultAsync<T>(IConsumeContext<T> context, Exception exception, CancellationToken token = default)
        where T : class
    {
        logger.LogError(exception, "[ConsumeObserver] Fault {Message}", typeof(T).Name);
        return Task.CompletedTask;
    }
}