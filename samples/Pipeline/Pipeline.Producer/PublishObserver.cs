using FxLink.Abstractions;
using FxLink.Contexts;

namespace Pipeline.Producer;

// Sees every message this service publishes: before, after, and when publishing fails.
public sealed class PublishObserver(ILogger<PublishObserver> logger) : IPublishObserver
{
    public Task PrePublishAsync<T>(IPublishContext<T> context, CancellationToken token = default) where T : class
    {
        logger.LogInformation("[Producer] Publishing {Message}", typeof(T).Name);
        return Task.CompletedTask;
    }

    public Task PostPublishAsync<T>(IPublishContext<T> context, CancellationToken token = default) where T : class
    {
        logger.LogInformation("[Producer] Published {Message}", typeof(T).Name);
        return Task.CompletedTask;
    }

    public Task PublishFaultAsync<T>(IPublishContext<T> context, Exception exception, CancellationToken token = default)
        where T : class
    {
        logger.LogError(exception, "[Producer] Publishing {Message} failed", typeof(T).Name);
        return Task.CompletedTask;
    }
}
