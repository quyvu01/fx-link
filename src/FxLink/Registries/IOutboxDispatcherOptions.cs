namespace FxLink.Registries;

public interface IOutboxDispatcherOptions
{
    TimeSpan PollInterval { get; set; }
    TimeSpan LeaseDuration { get; set; }
    TimeSpan LeaseRenewInterval { get; set; }
    int MaxAttemptsBeforeDeadLetter { get; set; }

    /// <summary>
    /// The longest one send to the broker may take. A send that takes longer is canceled and counts as a failure, so a
    /// broker that accepts the connection but never answers cannot hold a partition's lease forever.
    /// </summary>
    TimeSpan SendTimeout { get; set; }

    int MaxMessagesPerPartitionPerTick { get; set; }
    int MaxPartitionsPerTick { get; set; }
    TimeSpan RetentionPeriod { get; set; }
    TimeSpan CleanupInterval { get; set; }
}