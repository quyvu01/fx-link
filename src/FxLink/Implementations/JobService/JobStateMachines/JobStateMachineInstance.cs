using FxLink.Abstractions.StateMachine;

namespace FxLink.Implementations.JobService.JobStateMachines;

internal sealed class JobStateMachineInstance : IStateMachineInstance, IVersion
{
    public Guid CorrelationId { get; set; }
    public Guid JobTypeId { get; set; }
    public string AssemblyQualifiedName { get; set; }
    public string Properties { get; set; }
    public Guid AttemptId { get; set; }
    public int RetryAttempt { get; set; }
    public TimeSpan? RetryDelay { get; set; }
    public TimeSpan? Duration { get; set; }
    public DateTime ReceivedTime { get; set; }
    public DateTime? StartedTime { get; set; }
    public DateTime? CompletedTime { get; set; }
    public DateTime? FaultTime { get; set; }
    public string Reason { get; set; }
    public string ExceptionType { get; set; }
    public long? LastProgressValue { get; set; }
    public long? LastProgressLimit { get; set; }
    public long? LastProgressSequenceNumber { get; set; }
    public string JobState { get; set; }
    public Guid? SlotWaitToken { get; set; }
    public Guid? RetryDelayToken { get; set; }
    public string State { get; set; }
    public long Version { get; set; }
}
