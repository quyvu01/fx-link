using FxLink.Abstractions;
using FxLink.Contexts;

namespace Observers.Publishers;

public sealed class PublishObserver(ILogger<PublishObserver> logger) : IPublishObserver
{
    public Task PrePublishAsync<T>(IPublishContext<T> context, CancellationToken token = default) where T : class
    {
        logger.LogInformation("[PublishObserver] Pre  {Message}", typeof(T).Name);
        return Task.CompletedTask;
    }

    public Task PostPublishAsync<T>(IPublishContext<T> context, CancellationToken token = default) where T : class
    {
        logger.LogInformation("[PublishObserver] Post {Message}", typeof(T).Name);
        return Task.CompletedTask;
    }

    public Task PublishFaultAsync<T>(IPublishContext<T> context, Exception exception, CancellationToken token = default)
        where T : class
    {
        logger.LogError(exception, "[PublishObserver] Fault {Message}", typeof(T).Name);
        return Task.CompletedTask;
    }
}