using FxLink.Abstractions.StateMachine;
using FxLink.Contexts;
using FxLink.Implementations.JobService.JobStateMachines.Events;
using FxLink.Implementations.StateMachines;
using FxLink.Registries;
using FxLink.Statics;

namespace FxLink.Implementations.JobService.JobStateMachines;

// Rules to keep in mind when editing this machine:
//  - Schedule must be the LAST message a chain sends: it leaves its delay and routing headers on the
//    scoped publisher, so anything published after it would be delayed too.
//  - TransitionTo comes before publishing, so a fast reply does not meet the old state.
//  - "Completed" is the engine's final state (the instance is removed); "Succeeded" is a finished job we keep.
internal sealed class JobStateMachine : StateMachine<JobStateMachineInstance>
{
    private readonly IJobConsumerConfigurator _settings;

    public IState AllocatingJobSlot { get; private set; }
    public IState WaitingForSlot { get; private set; }
    public IState StartingJobAttempt { get; private set; }
    public IState Started { get; private set; }
    public IState WaitingToRetry { get; private set; }
    public IState CancellationPending { get; private set; }
    public IState Succeeded { get; private set; }
    public IState Faulted { get; private set; }
    public IState Canceled { get; private set; }

    public IEvent<IJobSubmitted> JobSubmitted { get; private set; }
    public IEvent<IJobSlotAllocated> JobSlotAllocated { get; private set; }
    public IEvent<IJobSlotUnavailable> JobSlotUnavailable { get; private set; }
    public IEvent<IJobAttemptStarted> AttemptStarted { get; private set; }
    public IEvent<IJobAttemptCompleted> AttemptCompleted { get; private set; }
    public IEvent<IJobAttemptFaulted> AttemptFaulted { get; private set; }
    public IEvent<IJobAttemptCanceled> AttemptCanceled { get; private set; }
    public IEvent<ISetJobProgress> SetJobProgress { get; private set; }
    public IEvent<ISaveJobState> SaveJobState { get; private set; }
    public IEvent<ICancelJob> CancelJob { get; private set; }
    public IEvent<IRetryJob> RetryJob { get; private set; }
    public IEvent<IFinalizeJob> FinalizeJob { get; private set; }
    public IEvent<IJobCompleted> JobCompleted { get; private set; }
    public ISchedule<IJobSlotWaitElapsed> SlotWaitElapsed { get; private set; }
    public ISchedule<IJobRetryDelayElapsed> RetryDelayElapsed { get; private set; }

    public JobStateMachine(IJobConsumerConfigurator settings)
    {
        _settings = settings;
        ConfigureEvents();

        ConfigureJobSubmitted();
        ConfigureSlotAllocation();
        ConfigureAttemptOutcomes();
        ConfigureProgress();
        ConfigureCancel();
        ConfigureRetryAndFinalize();

        During([
                AllocatingJobSlot, WaitingForSlot, StartingJobAttempt, Started, WaitingToRetry, CancellationPending,
                Succeeded, Faulted, Canceled
            ],
            Ignore(JobSubmitted)); // duplicate submission

        RemoveInstanceWhenCompleted();
    }

    private void ConfigureEvents()
    {
        Event(JobSubmitted, e => e.CorrelationId(x => x.Message.JobId));
        Event(JobSlotAllocated, e => e.CorrelationId(x => x.Message.JobId).OnMissingInstance(m => m.Discard()));
        Event(JobSlotUnavailable, e => e.CorrelationId(x => x.Message.JobId).OnMissingInstance(m => m.Discard()));
        Event(AttemptStarted, e => e.CorrelationId(x => x.Message.JobId).OnMissingInstance(m => m.Discard()));
        Event(AttemptCompleted, e => e.CorrelationId(x => x.Message.JobId).OnMissingInstance(m => m.Discard()));
        Event(AttemptFaulted, e => e.CorrelationId(x => x.Message.JobId).OnMissingInstance(m => m.Discard()));
        Event(AttemptCanceled, e => e.CorrelationId(x => x.Message.JobId).OnMissingInstance(m => m.Discard()));
        Event(SetJobProgress, e => e.CorrelationId(x => x.Message.JobId).OnMissingInstance(m => m.Discard()));
        Event(SaveJobState, e => e.CorrelationId(x => x.Message.JobId).OnMissingInstance(m => m.Discard()));
        Event(CancelJob, e => e.CorrelationId(x => x.Message.JobId).OnMissingInstance(m => m.Discard()));
        Event(RetryJob, e => e.CorrelationId(x => x.Message.JobId).OnMissingInstance(m => m.Discard()));
        Event(FinalizeJob, e => e.CorrelationId(x => x.Message.JobId).OnMissingInstance(m => m.Discard()));
        Event(JobCompleted, e => e.CorrelationId(x => x.Message.JobId).OnMissingInstance(m => m.Discard()));

        Schedule(SlotWaitElapsed, s =>
        {
            s.TokenIdProvider = x => x.SlotWaitToken;
            s.DelayProvider = _ => _settings.SlotWaitTime;
            s.Received = r => r.CorrelationId(x => x.Message.JobId);
        });
        Schedule(RetryDelayElapsed, s =>
        {
            s.TokenIdProvider = x => x.RetryDelayToken;
            s.DelayProvider = ctx => ctx.Instance.RetryDelay ?? TimeSpan.Zero;
            s.Received = r => r.CorrelationId(x => x.Message.JobId);
        });
    }

    private void ConfigureJobSubmitted()
    {
        Initially(When(JobSubmitted)
            .Then(ctx =>
            {
                ctx.Instance.JobTypeId = ctx.Message.JobTypeId;
                ctx.Instance.AssemblyQualifiedName = ctx.Message.AssemblyQualifiedName;
                ctx.Instance.Properties = ctx.Message.Properties;
                ctx.Instance.ReceivedTime = DateTime.UtcNow;
                ctx.Instance.AttemptId = Id.New();
            })
            .TransitionTo(AllocatingJobSlot)
            .Publish<IAllocateJobSlot>(AllocateSlot));
    }

    private void ConfigureSlotAllocation()
    {
        During(AllocatingJobSlot,
            When(JobSlotAllocated)
                .TransitionTo(StartingJobAttempt)
                .Publish<IStartJobAttempt>(ctx => new
                {
                    JobId = ctx.Instance.CorrelationId,
                    ctx.Instance.AttemptId,
                    ctx.Instance.JobTypeId,
                    ctx.Message.InstanceId,
                    ctx.Instance.RetryAttempt,
                    ctx.Instance.AssemblyQualifiedName,
                    ctx.Instance.Properties,
                    ctx.Instance.LastProgressValue,
                    ctx.Instance.LastProgressLimit,
                    ctx.Instance.JobState
                }),
            When(JobSlotUnavailable)
                .TransitionTo(WaitingForSlot)
                .Schedule(SlotWaitElapsed, ctx => new { JobId = ctx.Instance.CorrelationId }));

        During(WaitingForSlot,
            When(SlotWaitElapsed.Received)
                .TransitionTo(AllocatingJobSlot)
                .Publish<IAllocateJobSlot>(AllocateSlot));

        During([
                AllocatingJobSlot, StartingJobAttempt, Started, WaitingToRetry, CancellationPending, Succeeded,
                Faulted, Canceled
            ],
            Ignore(SlotWaitElapsed.Received));

        During([WaitingForSlot, StartingJobAttempt, Started, WaitingToRetry, Succeeded, Faulted, Canceled],
            Ignore(JobSlotAllocated),
            Ignore(JobSlotUnavailable));
    }

    private void ConfigureAttemptOutcomes()
    {
        // StartingJobAttempt accepts the outcomes too: they can overtake AttemptStarted.
        During(StartingJobAttempt, Started,
            When(AttemptStarted)
                .If(ctx => ctx.Message.AttemptId == ctx.Instance.AttemptId, current => current
                    .Then(ctx => ctx.Instance.StartedTime = DateTime.UtcNow)
                    .TransitionTo(Started)
                    .Publish<IJobStarted>(ctx => new
                    {
                        JobId = ctx.Instance.CorrelationId,
                        ctx.Instance.AttemptId,
                        ctx.Instance.RetryAttempt
                    })),
            When(AttemptCompleted)
                .If(ctx => ctx.Message.AttemptId == ctx.Instance.AttemptId, current => current
                    .Then(ctx =>
                    {
                        ctx.Instance.CompletedTime = DateTime.UtcNow;
                        ctx.Instance.Duration = ctx.Message.Duration;
                    })
                    .TransitionTo(Succeeded)
                    .Publish<IJobSlotReleased>(ctx => ReleaseSlot(ctx.Instance, false))
                    .Publish<ICompleteJob>(ctx => new
                    {
                        JobId = ctx.Instance.CorrelationId,
                        ctx.Instance.JobTypeId,
                        ctx.Instance.Properties,
                        ctx.Instance.Duration
                    })
                    .Publish<IJobCompleted>(ctx => new
                    {
                        JobId = ctx.Instance.CorrelationId,
                        ctx.Instance.AssemblyQualifiedName,
                        ctx.Instance.Properties,
                        ctx.Instance.Duration
                    })),
            When(AttemptFaulted)
                .If(ctx => ctx.Message.AttemptId == ctx.Instance.AttemptId, current => current
                    .Then(ctx =>
                    {
                        ctx.Instance.FaultTime = DateTime.UtcNow;
                        ctx.Instance.Reason = ctx.Message.Reason;
                        ctx.Instance.ExceptionType = ctx.Message.ExceptionType;
                        ctx.Instance.RetryDelay = ctx.Message.RetryDelay;
                    })
                    .IfElse(ctx => ctx.Message.RetryDelay.HasValue,
                        retry => retry
                            .TransitionTo(WaitingToRetry)
                            .Publish<IJobSlotReleased>(ctx => ReleaseSlot(ctx.Instance, ctx.Message.Suspect))
                            .Schedule(RetryDelayElapsed,
                                ctx => new { JobId = ctx.Instance.CorrelationId }),
                        fault => fault
                            .TransitionTo(Faulted)
                            .Publish<IJobSlotReleased>(ctx => ReleaseSlot(ctx.Instance, ctx.Message.Suspect))
                            .Publish<IFaultJob>(ctx => new
                            {
                                JobId = ctx.Instance.CorrelationId,
                                ctx.Instance.JobTypeId,
                                ctx.Instance.Properties,
                                ctx.Instance.ExceptionType,
                                ctx.Instance.Reason
                            })
                            .Publish<IJobFaulted>(ctx => new
                            {
                                JobId = ctx.Instance.CorrelationId,
                                ctx.Instance.AssemblyQualifiedName,
                                ctx.Instance.Properties,
                                ctx.Instance.Reason
                            }))),
            When(AttemptCanceled)
                .If(ctx => ctx.Message.AttemptId == ctx.Instance.AttemptId, current => current
                    .Then(ctx => ctx.Instance.Reason = ctx.Message.Reason)
                    .IfElse(ctx => ctx.Message.Reason == JobCancellationReasons.Shutdown,
                        shutdown => shutdown
                            // A new attempt, so late messages of the stopped one are ignored.
                            .Then(ctx => ctx.Instance.AttemptId = Id.New())
                            .TransitionTo(WaitingForSlot)
                            .Publish<IJobSlotReleased>(ctx => ReleaseSlot(ctx.Instance, false))
                            .Schedule(SlotWaitElapsed,
                                ctx => new { JobId = ctx.Instance.CorrelationId }),
                        canceled => canceled
                            .TransitionTo(Canceled)
                            .Publish<IJobSlotReleased>(ctx => ReleaseSlot(ctx.Instance, false))
                            .Publish<IJobCanceled>(ctx => new
                            {
                                JobId = ctx.Instance.CorrelationId,
                                ctx.Instance.Reason
                            }))));

        During([AllocatingJobSlot, WaitingForSlot, WaitingToRetry, CancellationPending, Succeeded, Faulted, Canceled],
            Ignore(AttemptStarted),
            Ignore(AttemptCompleted),
            Ignore(AttemptFaulted),
            Ignore(AttemptCanceled));

        During([
                AllocatingJobSlot, WaitingForSlot, StartingJobAttempt, Started, CancellationPending, Succeeded, Faulted,
                Canceled
            ],
            Ignore(RetryDelayElapsed.Received));

        During(WaitingToRetry,
            When(RetryDelayElapsed.Received)
                .Then(ctx => NewRetryAttempt(ctx.Instance))
                .TransitionTo(AllocatingJobSlot)
                .Publish<IAllocateJobSlot>(AllocateSlot));
    }

    private void ConfigureProgress()
    {
        During([StartingJobAttempt, Started, WaitingToRetry, Succeeded, Faulted, Canceled],
            When(SetJobProgress)
                .If(ctx => ctx.Message.AttemptId == ctx.Instance.AttemptId &&
                           ctx.Message.SequenceNumber > (ctx.Instance.LastProgressSequenceNumber ?? 0),
                    newer => newer.Then(ctx =>
                    {
                        ctx.Instance.LastProgressSequenceNumber = ctx.Message.SequenceNumber;
                        ctx.Instance.LastProgressValue = ctx.Message.Value;
                        ctx.Instance.LastProgressLimit = ctx.Message.Limit;
                    })),
            When(SaveJobState)
                .If(ctx => ctx.Message.AttemptId == ctx.Instance.AttemptId,
                    current => current.Then(ctx => ctx.Instance.JobState = ctx.Message.JobState)));

        During(AllocatingJobSlot, WaitingForSlot, CancellationPending,
            Ignore(SetJobProgress),
            Ignore(SaveJobState));
    }

    private void ConfigureCancel()
    {
        During(WaitingForSlot, WaitingToRetry,
            When(CancelJob)
                .Unschedule(SlotWaitElapsed)
                .Unschedule(RetryDelayElapsed)
                .Then(ctx => ctx.Instance.Reason = ReasonOf(ctx.Message))
                .TransitionTo(Canceled)
                .Publish<IJobCanceled>(ctx => new { JobId = ctx.Instance.CorrelationId, ctx.Instance.Reason }));

        During(StartingJobAttempt, Started,
            When(CancelJob)
                .Publish<ICancelJobAttempt>(ctx => new
                {
                    JobId = ctx.Instance.CorrelationId,
                    ctx.Instance.AttemptId,
                    Reason = ReasonOf(ctx.Message)
                }));

        // The slot request is in flight: wait for its answer, then give the slot back.
        During(AllocatingJobSlot,
            When(CancelJob)
                .Then(ctx => ctx.Instance.Reason = ReasonOf(ctx.Message))
                .TransitionTo(CancellationPending));

        During(CancellationPending,
            When(JobSlotAllocated)
                .TransitionTo(Canceled)
                .Publish<IJobSlotReleased>(ctx => ReleaseSlot(ctx.Instance, false))
                .Publish<IJobCanceled>(ctx => new { JobId = ctx.Instance.CorrelationId, ctx.Instance.Reason }),
            When(JobSlotUnavailable)
                .TransitionTo(Canceled)
                .Publish<IJobCanceled>(ctx => new { JobId = ctx.Instance.CorrelationId, ctx.Instance.Reason }),
            Ignore(CancelJob));

        During(Succeeded, Faulted, Canceled, Ignore(CancelJob));
    }

    private void ConfigureRetryAndFinalize()
    {
        During([WaitingForSlot, WaitingToRetry, Faulted, Canceled],
            When(RetryJob)
                .Unschedule(SlotWaitElapsed)
                .Unschedule(RetryDelayElapsed)
                .Then(ctx => NewRetryAttempt(ctx.Instance))
                .TransitionTo(AllocatingJobSlot)
                .Publish<IAllocateJobSlot>(AllocateSlot));

        During([AllocatingJobSlot, StartingJobAttempt, Started, CancellationPending, Succeeded],
            Ignore(RetryJob));

        During(Succeeded, Faulted, Canceled,
            When(FinalizeJob).Complete());

        // As MassTransit does: the job is removed when its own completion notification comes back.
        During(Succeeded,
            When(JobCompleted).If(_ => _settings.FinalizeCompleted, remove => remove.Complete()));

        During([
                AllocatingJobSlot, WaitingForSlot, StartingJobAttempt, Started, WaitingToRetry, CancellationPending,
                Faulted, Canceled
            ],
            Ignore(JobCompleted));

        During([AllocatingJobSlot, WaitingForSlot, StartingJobAttempt, Started, WaitingToRetry, CancellationPending],
            Ignore(FinalizeJob));
    }

    private static void NewRetryAttempt(JobStateMachineInstance instance)
    {
        instance.AttemptId = Id.New();
        instance.RetryAttempt++;
        instance.LastProgressSequenceNumber = null; // sequence numbers restart with every attempt
    }

    private static string ReasonOf(ICancelJob message) =>
        string.IsNullOrWhiteSpace(message.Reason) ? JobCancellationReasons.CancellationRequested : message.Reason;

    private static object AllocateSlot<TMessage>(IStateMachineContext<JobStateMachineInstance, TMessage> ctx)
        where TMessage : class =>
        new { JobId = ctx.Instance.CorrelationId, ctx.Instance.JobTypeId };

    private static object ReleaseSlot(JobStateMachineInstance instance, bool suspect) =>
        new { JobId = instance.CorrelationId, instance.JobTypeId, Suspect = suspect };
}
