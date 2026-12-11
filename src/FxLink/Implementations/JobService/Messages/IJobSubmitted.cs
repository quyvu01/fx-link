namespace FxLink.Implementations.JobService.Messages;

public interface IJobSubmitted
{
    Guid JobId { get; }
    Guid JobTypeId { get; }
    string AssemblyQualifiedName { get; }
    string Properties { get; }
}
