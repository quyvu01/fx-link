using FxLink.Registries.Implementations;

namespace FxLink.Registries;

internal class JobConsumerConfigurator : IJobConsumerConfigurator
{
    public TimeSpan SlotWaitTime { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan StatusCheckInterval { get; set; } = TimeSpan.FromMinutes(1);
    public TimeSpan HeartbeatTimeout { get; set; } = TimeSpan.FromMinutes(5);
    public int SuspectJobRetryCount { get; set; } = 3;
    public TimeSpan? SuspectJobRetryDelay { get; set; }
    public bool FinalizeCompleted { get; set; } = true;
    public int? ConcurrentMessageLimit { get; set; } = 16;
}