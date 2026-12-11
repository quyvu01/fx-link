namespace FxLink.Registries.Implementations;

internal class JobConsumerConfigurator : IJobConsumerConfigurator, IJobConsumerConfiguratorInternal
{
    public TimeSpan SlotWaitTime { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan StatusCheckInterval { get; set; } = TimeSpan.FromMinutes(1);
    public TimeSpan HeartbeatTimeout { get; set; } = TimeSpan.FromMinutes(5);
    public int SuspectJobRetryCount { get; set; } = 3;
    public TimeSpan? SuspectJobRetryDelay { get; set; }
    public bool FinalizeCompleted { get; set; } = true;
    public int? ConcurrentMessageLimit { get; set; } = 16;
    public int ConcurrentJobLimit { get; set; } = 1;
    public int? GlobalConcurrentJobLimit { get; set; }
    public TimeSpan JobTimeout { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan JobCancellationTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public Func<IStateMachineSetup> JobStateMachineSetupCallback { get; internal set; }
    public Func<IStateMachineSetup> JobTypeStateMachineSetupCallback { get; internal set; }
    public Func<IStateMachineSetup> JobAttemptStateMachineSetupCallback { get; internal set; }
}