using FxLink.Abstractions;
using FxLink.Abstractions.JobService;
using FxLink.Contexts;
using Microsoft.Extensions.Logging;

namespace FxLink.Implementations.JobService;

internal sealed class JobConsumer<TMessage>(ILogger<JobConsumer<TMessage>> logger)
    : IConsumer<IJobRequest<TMessage>> where TMessage : class
{
    public async Task ConsumeAsync(IConsumeContext<IJobRequest<TMessage>> context, CancellationToken token = default)
    {
        logger.LogInformation("Starting job consumer");
        await Task.Yield();
    }
}