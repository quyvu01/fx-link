using FxLink.Abstractions;
using FxLink.Abstractions.JobService;
using FxLink.Contexts;
using FxLink.Implementations.JobService.JobStateMachines.Events;
using Microsoft.Extensions.Logging;

namespace FxLink.Implementations.JobService;

// Known limitation: these messages are published, not sent to one instance. With more than one instance
// per job type they can reach an instance other than InstanceId, which has to drop them.

internal sealed class StartJobConsumer<TConsumer, TJob>(
    JobRunner runner,
    ILogger<StartJobConsumer<TConsumer, TJob>> logger = null)
    : IConsumer<IStartJob> where TConsumer : IJobConsumer<TJob> where TJob : class
{
    public Task ConsumeAsync(IConsumeContext<IStartJob> context, CancellationToken token = default)
    {
        var message = context.Message;
        if (message.JobTypeId != JobTypeIds.Of(typeof(TJob))) return Task.CompletedTask;
        if (message.InstanceId == runner.InstanceId) return runner.StartAsync<TConsumer, TJob>(message);

        logger?.LogWarning("Job {JobId} is assigned to instance {InstanceId}, not this one", message.JobId,
            message.InstanceId);
        return Task.CompletedTask;
    }
}

internal sealed class CheckJobAttemptStatusConsumer(JobRunner runner) : IConsumer<ICheckJobAttemptStatus>
{
    public Task ConsumeAsync(IConsumeContext<ICheckJobAttemptStatus> context, CancellationToken token = default)
    {
        var message = context.Message;
        // Silence is the answer for an unknown job: the attempt state machine then treats it as lost.
        if (message.InstanceId != runner.InstanceId || !runner.IsRunning(message.JobId, message.AttemptId))
            return Task.CompletedTask;

        return runner.PublishAsync<IJobAttemptStatus>(new
            { message.JobId, message.AttemptId, Status = JobAttemptStatusKind.Running }, token);
    }
}

internal sealed class CancelRunningJobConsumer(JobRunner runner) : IConsumer<ICancelRunningJob>
{
    public Task ConsumeAsync(IConsumeContext<ICancelRunningJob> context, CancellationToken token = default)
    {
        var message = context.Message;
        if (message.InstanceId == runner.InstanceId)
            runner.Cancel(message.JobId, message.AttemptId, message.Reason);
        return Task.CompletedTask;
    }
}
