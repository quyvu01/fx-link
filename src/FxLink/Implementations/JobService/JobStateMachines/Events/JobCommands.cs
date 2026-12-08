// Job state machine -> FinalizeJobConsumer<TJob>, which publishes the typed notifications: the state machine
// only has the job as text and cannot name its type.
namespace FxLink.Implementations.JobService.JobStateMachines.Events;

public interface ICompleteJob
{
    Guid JobId { get; }
    Guid JobTypeId { get; }
    string Properties { get; }
    TimeSpan? Duration { get; }
}

public interface IFaultJob
{
    Guid JobId { get; }
    Guid JobTypeId { get; }
    string Properties { get; }
    string ExceptionType { get; }
    string Reason { get; }
}
