// Job <-> JobType state machines, plus the heartbeat every job service instance publishes.
namespace FxLink.Implementations.JobService.JobStateMachines.Events;

public interface IAllocateJobSlot
{
    Guid JobId { get; }
    Guid JobTypeId { get; }
}

public interface IJobSlotAllocated
{
    Guid JobId { get; }
    Guid InstanceId { get; }
}

public interface IJobSlotUnavailable
{
    Guid JobId { get; }
}

public interface IJobSlotReleased
{
    Guid JobId { get; }
    Guid JobTypeId { get; }

    /// <summary>The instance did not answer in time, so it is removed from the job type.</summary>
    bool Suspect { get; }
}

public interface ISetConcurrentJobLimit
{
    Guid JobTypeId { get; }
    Guid InstanceId { get; }
    int ConcurrentJobLimit { get; }
    int? GlobalConcurrentJobLimit { get; }
    ConcurrentLimitKind Kind { get; }
}

public enum ConcurrentLimitKind
{
    Configured,
    Heartbeat,
    Stopped
}

/// <summary>Scheduled by the job state machine while it waits for a free slot.</summary>
public interface IJobSlotWaitElapsed
{
    Guid JobId { get; }
}

/// <summary>Scheduled by the job state machine before it retries a faulted attempt.</summary>
public interface IJobRetryDelayElapsed
{
    Guid JobId { get; }
}
