using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Abstractions.JobService;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.Implementations.JobService.JobStateMachines.Events;

namespace FxLink.Implementations.JobService;

internal sealed class JobSubmittedConsumer<TJob> : IConsumer<IJobSubmit<TJob>> where TJob : class
{
    public async Task ConsumeAsync(IConsumeContext<IJobSubmit<TJob>> context, CancellationToken token = default)
    {
        await context.PublishAsync<IJobSubmitted>(new
        {
            context.Message.JobId,
            JobTypeId = JobTypeIds.Of(typeof(TJob)),
            typeof(TJob).AssemblyQualifiedName,
            Properties = JsonSerializer.Serialize(context.Message.Job, DistributedConfigurators.JsonSerializerOptions)
        }, token: token);
        await Task.Yield();
    }
}