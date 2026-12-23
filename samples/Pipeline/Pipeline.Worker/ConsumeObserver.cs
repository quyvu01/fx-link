using FxLink.Abstractions;
using FxLink.Contexts;

namespace Pipeline.Worker;

// Sees every message this service consumes: before, after, and when the consumer throws.
public sealed class ConsumeObserver(ILogger<ConsumeObserver> logger) : IConsumeObserver
{
    public Task PreConsumeAsync<T>(IConsumeContext<T> context, CancellationToken token = default) where T : class
    {
        logger.LogInformation("[Observer] Consuming {Message}", typeof(T).Name);
        return Task.CompletedTask;
    }

    public Task PostConsumeAsync<T>(IConsumeContext<T> context, CancellationToken token = default) where T : class
    {
        logger.LogInformation("[Observer] Consumed {Message}", typeof(T).Name);
        return Task.CompletedTask;
    }

    public Task ConsumeFaultAsync<T>(IConsumeContext<T> context, Exception exception,
        CancellationToken token = default) where T : class
    {
        logger.LogWarning("[Observer] {Message} failed: {Reason}", typeof(T).Name, exception.Message);
        return Task.CompletedTask;
    }
}
