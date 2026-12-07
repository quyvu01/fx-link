namespace FxLink.Registries.Implementations;

public interface IJobConsumerConfigurator
{
    public TimeSpan SlotWaitTime { get; set; }
    public TimeSpan StatusCheckInterval { get; set; }
    public TimeSpan HeartbeatTimeout { get; set; }
    public int SuspectJobRetryCount { get; set; }
    public TimeSpan? SuspectJobRetryDelay { get; set; }
    public bool FinalizeCompleted { get; set; }
    int? ConcurrentMessageLimit { get; set; }
}