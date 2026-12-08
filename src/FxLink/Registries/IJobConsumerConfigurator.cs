namespace FxLink.Registries;

public interface IJobConsumerConfigurator
{
    public TimeSpan SlotWaitTime { get; set; }
    public TimeSpan StatusCheckInterval { get; set; }
    public TimeSpan HeartbeatTimeout { get; set; }
    public int SuspectJobRetryCount { get; set; }
    public TimeSpan? SuspectJobRetryDelay { get; set; }
    public bool FinalizeCompleted { get; set; }
    int? ConcurrentMessageLimit { get; set; }

    /// <summary>Jobs of one type that a single service instance runs at the same time.</summary>
    int ConcurrentJobLimit { get; set; }

    /// <summary>Jobs of one type running at the same time across all instances; null means no limit.</summary>
    int? GlobalConcurrentJobLimit { get; set; }

    /// <summary>An attempt running longer than this is canceled and reported as faulted.</summary>
    TimeSpan JobTimeout { get; set; }

    /// <summary>How long a stopping instance waits for its canceled jobs.</summary>
    TimeSpan JobCancellationTimeout { get; set; }
}