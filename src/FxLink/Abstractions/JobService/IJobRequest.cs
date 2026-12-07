namespace FxLink.Abstractions.JobService;

public interface IJobRequest<TJob> where TJob : class
{
    TJob Job { get; set; }
}