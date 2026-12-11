namespace FxLink.JobService;

public static class JobCancellationReasons
{
    /// <summary>The instance is stopping: the job is not canceled, it goes back to wait for a slot.</summary>
    public const string Shutdown = "Shutdown";

    public const string CancellationRequested = "CancellationRequested";

    /// <summary>The attempt was given up on (it stopped answering); the instance stops it without reporting.</summary>
    public const string Abandoned = "Abandoned";
}
