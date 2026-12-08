using FxLink.Abstractions.StateMachine;
using FxLink.Contexts;
using FxLink.Implementations.JobService.JobStateMachines.Events;
using FxLink.Implementations.StateMachines;
using FxLink.Registries;

namespace FxLink.Implementations.JobService.JobStateMachines;

// One instance per job type: knows the live job service instances and hands out slots.
// Every job of a type goes through it, so it needs a pessimistic or optimistic concurrency mode.
internal sealed class JobTypeStateMachine : StateMachine<JobTypeStateMachineInstance>
{
    private readonly IJobConsumerConfigurator _settings;
    public IState Active { get; private set; }
    public IState Idle { get; private set; }

    public IEvent<IAllocateJobSlot> JobSlotRequested { get; private set; }
    public IEvent<IJobSlotReleased> JobSlotReleased { get; private set; }
    public IEvent<ISetConcurrentJobLimit> SetConcurrentJobLimit { get; private set; }

    public JobTypeStateMachine(IJobConsumerConfigurator settings)
    {
        _settings = settings;

        Event(JobSlotRequested, e => e.CorrelationId(x => x.Message.JobTypeId));
        Event(JobSlotReleased, e => e.CorrelationId(x => x.Message.JobTypeId).OnMissingInstance(m => m.Discard()));
        Event(SetConcurrentJobLimit, e => e.CorrelationId(x => x.Message.JobTypeId));

        During([Initial, Active, Idle],
            When(JobSlotRequested)
                .IfElse(TryAllocate,
                    allocated => allocated
                        .TransitionTo(Active)
                        .Publish<IJobSlotAllocated>(ctx => new
                        {
                            ctx.Message.JobId,
                            ctx.Instance.ActiveJobs.First(x => x.JobId == ctx.Message.JobId).InstanceId
                        }),
                    unavailable => unavailable
                        .If(ctx => ctx.Instance.ActiveJobs.Count == 0, empty => empty.TransitionTo(Idle))
                        .Publish<IJobSlotUnavailable>(ctx => new { ctx.Message.JobId })),
            When(SetConcurrentJobLimit)
                .Then(ApplyLimit)
                .If(ctx => ctx.Instance.State == Initial.Name, first => first.TransitionTo(Idle)));

        During(Active,
            When(JobSlotReleased)
                .Then(Release)
                .If(ctx => ctx.Instance.ActiveJobs.Count == 0, empty => empty.TransitionTo(Idle)));

        During(Idle, Ignore(JobSlotReleased));
    }

    private bool TryAllocate(IStateMachineContext<JobTypeStateMachineInstance, IAllocateJobSlot> ctx)
    {
        var jobType = ctx.Instance;
        if (jobType.ActiveJobs.Any(x => x.JobId == ctx.Message.JobId)) return true; // duplicate request

        var now = DateTime.UtcNow;
        jobType.Instances.RemoveAll(x => now - x.Updated > _settings.HeartbeatTimeout);

        if (jobType.ActiveJobs.Count >= jobType.GlobalConcurrentJobLimit) return false;

        // Least loaded first, then least recently used.
        var candidate = jobType.Instances
            .Select(x => (Instance: x, Load: jobType.ActiveJobs.Count(job => job.InstanceId == x.InstanceId)))
            .Where(x => x.Load < jobType.ConcurrentJobLimit)
            .OrderBy(x => x.Load)
            .ThenBy(x => x.Instance.Used)
            .Select(x => x.Instance)
            .FirstOrDefault();
        if (candidate is null) return false;

        Replace(jobType, candidate with { Used = now });
        jobType.ActiveJobs.Add(new ActiveJob(ctx.Message.JobId, candidate.InstanceId));
        return true;
    }

    private static void Release(IStateMachineContext<JobTypeStateMachineInstance, IJobSlotReleased> ctx)
    {
        var activeJob = ctx.Instance.ActiveJobs.FirstOrDefault(x => x.JobId == ctx.Message.JobId);
        if (activeJob is null) return;
        ctx.Instance.ActiveJobs.Remove(activeJob);
        if (ctx.Message.Suspect) ctx.Instance.Instances.RemoveAll(x => x.InstanceId == activeJob.InstanceId);
    }

    private static void ApplyLimit(IStateMachineContext<JobTypeStateMachineInstance, ISetConcurrentJobLimit> ctx)
    {
        var message = ctx.Message;
        if (message.Kind == ConcurrentLimitKind.Stopped)
        {
            ctx.Instance.Instances.RemoveAll(x => x.InstanceId == message.InstanceId);
            return;
        }

        var known = ctx.Instance.Instances.FirstOrDefault(x => x.InstanceId == message.InstanceId);
        Replace(ctx.Instance, new JobServiceInstance(message.InstanceId, DateTime.UtcNow, known?.Used));

        // A heartbeat sets the limits too, in case it arrives before (or instead of) the Configured message.
        ctx.Instance.ConcurrentJobLimit = message.ConcurrentJobLimit;
        ctx.Instance.GlobalConcurrentJobLimit = message.GlobalConcurrentJobLimit;
    }

    private static void Replace(JobTypeStateMachineInstance jobType, JobServiceInstance instance)
    {
        jobType.Instances.RemoveAll(x => x.InstanceId == instance.InstanceId);
        jobType.Instances.Add(instance);
    }
}