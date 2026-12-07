using FxLink.Contexts;

namespace FxLink.Abstractions.JobService;

public interface IJobConsumer<in TMessage> : IConsumer where TMessage : class
{
    Task RunAsync(IJobConsumeContext<TMessage> context);
}