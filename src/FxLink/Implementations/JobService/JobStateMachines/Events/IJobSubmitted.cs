namespace FxLink.Implementations.JobService.JobStateMachines.Events;

public interface IJobSubmitted
{
    Guid JobId { get; }
    Guid JobTypeId { get; }
    string AssemblyQualifiedName { get; }
    string Properties { get; }
}
