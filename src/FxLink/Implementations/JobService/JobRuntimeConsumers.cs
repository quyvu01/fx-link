using FxLink.Abstractions;
using FxLink.Abstractions.JobService;
using FxLink.Contexts;
using FxLink.Implementations.JobService.JobStateMachines.Events;

namespace FxLink.Implementations.JobService;

// These messages name an instance. Every instance has its own queue for them (IInstanceConsumer), receives
// each message and ignores the ones that are for another instance.

internal sealed class StartJobConsumer<TConsumer, TJob>(JobRunner runner)
    : IConsumer<IStartJob>, IInstanceConsumer where TConsumer : IJobConsumer<TJob> where TJob : class
{
    public Task ConsumeAsync(IConsumeContext<IStartJob> context, CancellationToken token = default)
    {
        var message = context.Message;
        if (message.JobTypeId != JobTypeIds.Of(typeof(TJob)) || message.InstanceId != runner.InstanceId)
            return Task.CompletedTask;

        return runner.StartAsync<TConsumer, TJob>(message);
    }
}

internal sealed class CheckJobAttemptStatusConsumer(JobRunner runner)
    : IConsumer<ICheckJobAttemptStatus>, IInstanceConsumer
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

internal sealed class CancelRunningJobConsumer(JobRunner runner)
    : IConsumer<ICancelRunningJob>, IInstanceConsumer
{
    public Task ConsumeAsync(IConsumeContext<ICancelRunningJob> context, CancellationToken token = default)
    {
        var message = context.Message;
        if (message.InstanceId == runner.InstanceId)
            runner.Cancel(message.JobId, message.AttemptId, message.Reason);
        return Task.CompletedTask;
    }
}
