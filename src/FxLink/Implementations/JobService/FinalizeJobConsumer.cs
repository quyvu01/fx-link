using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Abstractions.JobService;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.Faults;
using FxLink.Implementations.JobService.JobStateMachines.Events;

namespace FxLink.Implementations.JobService;

/// <summary>Publishes the outcome of a job with its type: <see cref="IJobCompleted{TJob}"/> or Fault of TJob.</summary>
internal sealed class FinalizeJobConsumer<TJob> : IConsumer<ICompleteJob>, IConsumer<IFaultJob>
    where TJob : class
{
    public Task ConsumeAsync(IConsumeContext<ICompleteJob> context, CancellationToken token = default)
    {
        var message = context.Message;
        if (message.JobTypeId != JobTypeIds.Of(typeof(TJob))) return Task.CompletedTask;

        return context.PublishAsync<IJobCompleted<TJob>>(new
        {
            message.JobId,
            Job = Deserialize(message.Properties),
            message.Duration
        }, token: token);
    }

    public Task ConsumeAsync(IConsumeContext<IFaultJob> context, CancellationToken token = default)
    {
        var message = context.Message;
        if (message.JobTypeId != JobTypeIds.Of(typeof(TJob))) return Task.CompletedTask;

        return context.PublishAsync(new Fault<TJob>(Deserialize(message.Properties))
        {
            FaultId = Guid.NewGuid().ToString(),
            FaultedMessageId = message.JobId.ToString(),
            Timestamp = DateTime.UtcNow,
            Exceptions = [new ExceptionInfo { ExceptionType = message.ExceptionType, Message = message.Reason }],
            Host = HostInfo.Current
        }, token);
    }

    private static TJob Deserialize(string properties) =>
        JsonSerializer.Deserialize<TJob>(properties, DistributedConfigurators.JsonSerializerOptions);
}
