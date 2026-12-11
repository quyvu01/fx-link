namespace FxLink.Implementations.JobService.Messages;

public interface IJobSubmit<out TJob> where TJob : class
{
    Guid JobId { get; }
    TJob Job { get; }
}
