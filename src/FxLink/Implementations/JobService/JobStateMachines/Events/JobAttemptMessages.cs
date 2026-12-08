// Messages around a single attempt: Job -> Attempt -> job service instance, and the reports coming back.
namespace FxLink.Implementations.JobService.JobStateMachines.Events;

public interface IStartJobAttempt
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    Guid JobTypeId { get; }
    Guid InstanceId { get; }
    int RetryAttempt { get; }
    string AssemblyQualifiedName { get; }
    string Properties { get; }
    long? LastProgressValue { get; }
    long? LastProgressLimit { get; }
    string JobState { get; }
}

/// <summary>For the job service instance identified by <see cref="InstanceId"/>.</summary>
public interface IStartJob
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    Guid JobTypeId { get; }
    Guid InstanceId { get; }
    int RetryAttempt { get; }
    string AssemblyQualifiedName { get; }
    string Properties { get; }
    long? LastProgressValue { get; }
    long? LastProgressLimit { get; }
    string JobState { get; }
}

/// <summary>Job -> Attempt state machine.</summary>
public interface ICancelJobAttempt
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    string Reason { get; }
}

/// <summary>Attempt state machine -> job service instance.</summary>
public interface ICancelRunningJob
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    Guid InstanceId { get; }
    string Reason { get; }
}

public interface ICheckJobAttemptStatus
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    Guid InstanceId { get; }
}

public interface IJobAttemptStatus
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    JobAttemptStatusKind Status { get; }
}

public enum JobAttemptStatusKind
{
    Running,
    Completed,
    Faulted,
    Canceled
}

public interface IJobAttemptStarted
{
    Guid JobId { get; }
    Guid AttemptId { get; }
}

public interface IJobAttemptCompleted
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    TimeSpan Duration { get; }
}

public interface IJobAttemptFaulted
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    string Reason { get; }
    string ExceptionType { get; }

    /// <summary>Null means no retry. The job service decides it from the job's retry policy.</summary>
    TimeSpan? RetryDelay { get; }

    bool Suspect { get; }
}

public interface IJobAttemptCanceled
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    string Reason { get; }
}

public interface ISetJobProgress
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    long SequenceNumber { get; }
    long Value { get; }
    long? Limit { get; }
}

public interface ISaveJobState
{
    Guid JobId { get; }
    Guid AttemptId { get; }
    string JobState { get; }
}

/// <summary>Scheduled by the attempt state machine to check that the attempt is still alive.</summary>
public interface IJobStatusCheckRequested
{
    Guid AttemptId { get; }
}
