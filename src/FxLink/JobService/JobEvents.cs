// Notifications an application can consume. A failed job is additionally published as Fault<TJob> (FxLink.Faults).
namespace FxLink.JobService;

public interface IJobStarted
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    int RetryAttempt { get; }
}

/// <summary><see cref="IJobStarted"/> for one job type.</summary>
public interface IJobStarted<TJob> where TJob : class
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    int RetryAttempt { get; }
}

public interface IJobCompleted
{
    Guid JobId { get; }
    string AssemblyQualifiedName { get; }
    string Properties { get; }
    TimeSpan? Duration { get; }
}

/// <summary><see cref="IJobCompleted"/> for one job type, with the job itself.</summary>
public interface IJobCompleted<out TJob> where TJob : class
{
    Guid JobId { get; }
    TJob Job { get; }
    TimeSpan? Duration { get; }
}

public interface IJobFaulted
{
    Guid JobId { get; }
    string AssemblyQualifiedName { get; }
    string Properties { get; }
    string Reason { get; }
}

public interface IJobCanceled
{
    Guid JobId { get; }
    string Reason { get; }
}
