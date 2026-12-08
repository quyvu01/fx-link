namespace FxLink.Abstractions.JobService;

public interface IJobSubmit<out TJob> where TJob : class
{
    Guid JobId { get; }
    TJob Job { get; }
}