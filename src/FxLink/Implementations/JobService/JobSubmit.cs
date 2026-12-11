using FxLink.Implementations.JobService.Messages;

namespace FxLink.Implementations.JobService;

internal class JobSubmit<TJob>(Guid jobId, TJob job) : IJobSubmit<TJob>
    where TJob : class
{
    public Guid JobId { get; } = jobId;
    public TJob Job { get; } = job;
}