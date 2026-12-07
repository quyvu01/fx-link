using FxLink.Abstractions.JobService;

namespace FxLink.Implementations.JobService;

internal class JobRequest<TJob> : IJobRequest<TJob> where TJob : class
{
    public TJob Job { get; set; }
}