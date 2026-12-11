// Commands an application sends about a job.
namespace FxLink.JobService;

public interface ICancelJob
{
    Guid JobId { get; }
    string Reason { get; }
}

/// <summary>Runs a faulted or canceled job again.</summary>
public interface IRetryJob
{
    Guid JobId { get; }
}

/// <summary>Removes a finished (completed, faulted or canceled) job.</summary>
public interface IFinalizeJob
{
    Guid JobId { get; }
}
