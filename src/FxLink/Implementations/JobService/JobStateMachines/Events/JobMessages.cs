// The public side of a job: commands an application sends, and notifications it can consume.
// A failed job is additionally published as Fault<TJob> (FxLink.Faults), like any other faulted message.

namespace FxLink.Implementations.JobService.JobStateMachines.Events;

public interface IJobSubmit<out TJob> where TJob : class
{
    Guid JobId { get; }
    TJob Job { get; }
}

public interface ICancelJob
{
    Guid JobId { get; }
    string Reason { get; }
}

/// <summary>Runs a faulted or canceled job again.</summary>
public interface IRetryJob
{
    Guid JobId { get; }
}

/// <summary>Removes a finished (completed, faulted or canceled) job.</summary>
public interface IFinalizeJob
{
    Guid JobId { get; }
}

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

public static class JobCancellationReasons
{
    /// <summary>The instance is stopping: the job is not canceled, it goes back to wait for a slot.</summary>
    public const string Shutdown = "Shutdown";

    public const string CancellationRequested = "CancellationRequested";

    /// <summary>The attempt was given up on (it stopped answering); the instance stops it without reporting.</summary>
    public const string Abandoned = "Abandoned";
}