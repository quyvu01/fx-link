using FxLink.Abstractions.StateMachine;

namespace FxLink.Implementations.JobService.JobStateMachines;

internal sealed class JobAttemptStateMachineInstance : IStateMachineInstance, IVersion
{
    /// <summary>The AttemptId.</summary>
    public Guid CorrelationId { get; set; }

    public Guid JobId { get; set; }
    public Guid InstanceId { get; set; }
    public int RetryAttempt { get; set; }
    public Guid? StatusCheckToken { get; set; }
    public string State { get; set; }
    public long Version { get; set; }
}
