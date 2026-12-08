using FxLink.Abstractions.StateMachine;

namespace FxLink.Implementations.JobService.JobStateMachines;

internal sealed class JobTypeStateMachineInstance : IStateMachineInstance, IVersion
{
    /// <summary>The JobTypeId.</summary>
    public Guid CorrelationId { get; set; }

    public int ConcurrentJobLimit { get; set; } = 1;
    public int? GlobalConcurrentJobLimit { get; set; }
    public List<ActiveJob> ActiveJobs { get; set; } = [];
    public List<JobServiceInstance> Instances { get; set; } = [];
    public string State { get; set; }
    public long Version { get; set; }
}

internal sealed record ActiveJob(Guid JobId, Guid InstanceId);

internal sealed record JobServiceInstance(Guid InstanceId, DateTime Updated, DateTime? Used);
