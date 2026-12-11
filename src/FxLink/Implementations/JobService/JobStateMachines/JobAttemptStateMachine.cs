using FxLink.Abstractions.StateMachine;
using FxLink.Contexts;
using FxLink.Implementations.JobService.JobStateMachines.Events;
using FxLink.Implementations.StateMachines;
using FxLink.Registries;

namespace FxLink.Implementations.JobService.JobStateMachines;

// Watches one attempt: Starting -> Running -> (status check) CheckingStatus -> Suspect -> faulted.
// The instance is removed as soon as the attempt ends; late messages are then discarded.
// Schedule must be the last message a chain sends (see JobStateMachine).
internal sealed class JobAttemptStateMachine : StateMachine<JobAttemptStateMachineInstance>
{
    private readonly IJobConsumerConfigurator _settings;

    public IState Starting { get; private set; }
    public IState Running { get; private set; }
    public IState CheckingStatus { get; private set; }
    public IState Suspect { get; private set; }

    public IEvent<IStartJobAttempt> StartJobAttempt { get; private set; }
    public IEvent<ICancelJobAttempt> CancelJobAttempt { get; private set; }
    public IEvent<IJobAttemptStarted> AttemptStarted { get; private set; }
    public IEvent<IJobAttemptCompleted> AttemptCompleted { get; private set; }
    public IEvent<IJobAttemptFaulted> AttemptFaulted { get; private set; }
    public IEvent<IJobAttemptCanceled> AttemptCanceled { get; private set; }
    public IEvent<IJobAttemptStatus> AttemptStatus { get; private set; }

    public ISchedule<IJobStatusCheckRequested> StatusCheckRequested { get; private set; }

    public JobAttemptStateMachine(IJobConsumerConfigurator settings)
    {
        _settings = settings;
        ConfigureEvents();

        Initially(When(StartJobAttempt)
            .Then(ctx =>
            {
                ctx.Instance.JobId = ctx.Message.JobId;
                ctx.Instance.InstanceId = ctx.Message.InstanceId;
                ctx.Instance.RetryAttempt = ctx.Message.RetryAttempt;
            })
            .TransitionTo(Starting)
            .Publish<IStartJob>(ctx => ctx.Message)
            .Schedule(StatusCheckRequested,
                ctx => new { AttemptId = ctx.Instance.CorrelationId }));

        During([Starting, Running, CheckingStatus, Suspect],
            Ignore(StartJobAttempt),
            When(AttemptCompleted).Unschedule(StatusCheckRequested).Complete(),
            When(AttemptCanceled).Unschedule(StatusCheckRequested).Complete(),
            When(AttemptFaulted).Unschedule(StatusCheckRequested).Complete(),
            When(CancelJobAttempt)
                .Publish<ICancelRunningJob>(ctx => new
                {
                    ctx.Instance.JobId,
                    AttemptId = ctx.Instance.CorrelationId,
                    ctx.Instance.InstanceId,
                    ctx.Message.Reason
                }));

        During(Starting,
            When(AttemptStarted).TransitionTo(Running),
            Ignore(AttemptStatus),
            When(StatusCheckRequested.Received)
                .Publish<IJobAttemptFaulted>(ctx => TimedOut(ctx.Instance, "The job service did not start the job"))
                .Publish<ICancelRunningJob>(ctx => Abandon(ctx.Instance))
                .Complete());

        During(Running,
            Ignore(AttemptStarted),
            When(StatusCheckRequested.Received)
                .TransitionTo(CheckingStatus)
                .Publish<ICheckJobAttemptStatus>(CheckStatus)
                .Schedule(StatusCheckRequested,
                    ctx => new { AttemptId = ctx.Instance.CorrelationId }));

        During(CheckingStatus,
            Ignore(AttemptStarted),
            When(StatusCheckRequested.Received)
                .TransitionTo(Suspect)
                .Publish<ICheckJobAttemptStatus>(CheckStatus)
                .Schedule(StatusCheckRequested,
                    ctx => new { AttemptId = ctx.Instance.CorrelationId }));

        During(Suspect,
            Ignore(AttemptStarted),
            When(StatusCheckRequested.Received)
                .Publish<IJobAttemptFaulted>(ctx => TimedOut(ctx.Instance, "The job status check timed out"))
                .Publish<ICancelRunningJob>(ctx => Abandon(ctx.Instance))
                .Complete());

        // Any other status means the instance is done with the job and reports the outcome itself.
        During(Running, CheckingStatus, Suspect,
            When(AttemptStatus)
                .IfElse(ctx => ctx.Message.Status == JobAttemptStatusKind.Running,
                    alive => alive.TransitionTo(Running),
                    done => done.Unschedule(StatusCheckRequested).Complete()));

        RemoveInstanceWhenCompleted();
    }

    private void ConfigureEvents()
    {
        Event(StartJobAttempt, e => e.CorrelationId(x => x.Message.AttemptId));
        Event(CancelJobAttempt, e => e.CorrelationId(x => x.Message.AttemptId).OnMissingInstance(m => m.Discard()));
        Event(AttemptStarted, e => e.CorrelationId(x => x.Message.AttemptId).OnMissingInstance(m => m.Discard()));
        Event(AttemptCompleted, e => e.CorrelationId(x => x.Message.AttemptId).OnMissingInstance(m => m.Discard()));
        Event(AttemptFaulted, e => e.CorrelationId(x => x.Message.AttemptId).OnMissingInstance(m => m.Discard()));
        Event(AttemptCanceled, e => e.CorrelationId(x => x.Message.AttemptId).OnMissingInstance(m => m.Discard()));
        Event(AttemptStatus, e => e.CorrelationId(x => x.Message.AttemptId).OnMissingInstance(m => m.Discard()));

        Schedule(StatusCheckRequested, s =>
        {
            s.TokenIdProvider = x => x.StatusCheckToken;
            s.DelayProvider = _ => _settings.StatusCheckInterval;
            s.Received = r => r.CorrelationId(x => x.Message.AttemptId);
        });
    }

    private static object CheckStatus(
        IStateMachineContext<JobAttemptStateMachineInstance, IJobStatusCheckRequested> ctx) =>
        new { ctx.Instance.JobId, AttemptId = ctx.Instance.CorrelationId, ctx.Instance.InstanceId };

    // The instance may only be unreachable, not dead: ask it to stop, so the retry does not run alongside it.
    private static object Abandon(JobAttemptStateMachineInstance instance) => new
    {
        instance.JobId,
        AttemptId = instance.CorrelationId,
        instance.InstanceId,
        Reason = JobCancellationReasons.Abandoned
    };

    private object TimedOut(JobAttemptStateMachineInstance instance, string reason) => new
    {
        instance.JobId,
        AttemptId = instance.CorrelationId,
        Reason = reason,
        ExceptionType = typeof(TimeoutException).FullName,
        RetryDelay = instance.RetryAttempt < _settings.SuspectJobRetryCount
            ? _settings.SuspectJobRetryDelay ?? _settings.SlotWaitTime
            : (TimeSpan?)null,
        Suspect = true
    };
}
