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

    /// <summary>Canceled on user cancel, job timeout and shutdown. The job has to observe it.</summary>
    CancellationToken CancellationToken { get; }

    /// <summary>Saves a checkpoint that the next attempt can read with <see cref="TryGetJobState{TState}"/>.</summary>
    Task SaveJobStateAsync<TState>(TState state) where TState : class;

    bool TryGetJobState<TState>(out TState state) where TState : class;
}

public interface IJobConsumeContext<out TMessage> : IJobConsumeContext where TMessage : class
{
    TMessage Job { get; }
}