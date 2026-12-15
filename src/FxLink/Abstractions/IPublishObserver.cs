using FxLink.Contexts;

namespace FxLink.Abstractions;

public interface IPublishObserver
{
    Task PrePublishAsync<T>(IPublishContext<T> context, CancellationToken token = default) where T : class;
    Task PostPublishAsync<T>(IPublishContext<T> context, CancellationToken token = default) where T : class;

    Task PublishFaultAsync<T>(IPublishContext<T> context, Exception exception, CancellationToken token = default)
        where T : class;
}