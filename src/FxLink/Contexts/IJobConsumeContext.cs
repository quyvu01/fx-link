using FxLink.Abstractions;

namespace FxLink.Contexts;

public interface IJobConsumeContext : IContext, IPublisher, IContextPayload
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    int RetryAttempt { get; }
    long? LastProgressValue { get; }
    long? LastProgressLimit { get; }
    TimeSpan ElapsedTime { get; }
    Task SetJobProgressAsync(long value, long? limit);
}

public interface IJobConsumeContext<out TMessage> : IJobConsumeContext where TMessage : class
{
    TMessage Job { get; }
}