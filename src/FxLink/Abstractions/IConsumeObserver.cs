using FxLink.Contexts;

namespace FxLink.Abstractions;

public interface IConsumeObserver
{
    Task PreConsumeAsync<T>(IConsumeContext<T> context, CancellationToken token = default) where T : class;
    Task PostConsumeAsync<T>(IConsumeContext<T> context, CancellationToken token = default) where T : class;
    Task ConsumeFaultAsync<T>(IConsumeContext<T> context, Exception exception, CancellationToken token = default)
        where T : class;
}