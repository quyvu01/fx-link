namespace FxLink.Entities;

/// <summary>
/// What happened to a routing slip. A subscription combines kinds to choose which events it wants
/// (<c>Completed | Faulted</c>); a published <see cref="RoutingSlipEvent"/> carries exactly one.
/// </summary>
[Flags]
public enum RoutingSlipEventKind
{
    /// <summary>No events.</summary>
    None = 0,

    /// <summary>Every activity executed and the itinerary is finished.</summary>
    Completed = 1,

    /// <summary>
    /// The routing slip faulted and its rollback is over: every activity that had completed was compensated, or there
    /// was nothing to compensate. The moment the fault happened is <see cref="ActivityFaulted"/>.
    /// </summary>
    Faulted = 2,

    // 4 was Compensated, dropped: Faulted is the end of a faulted slip. The value is left unused.

    /// <summary>The rollback itself failed and stopped: the activities not yet compensated stay as they are.</summary>
    CompensationFailed = 8,

    /// <summary>
    /// An activity ended the routing slip early: the steps after it are skipped (<see cref="RoutingSlipEvent.SkippedSteps"/>).
    /// It is not the end of the slip, <see cref="Completed"/> follows it, as after any slip that did not fault.
    /// </summary>
    Terminated = 16,

    /// <summary>The routing slip itinerary was revised.</summary>
    Revised = 32,

    /// <summary>One activity executed successfully.</summary>
    ActivityCompleted = 64,

    /// <summary>One activity faulted.</summary>
    ActivityFaulted = 128,

    /// <summary>One activity was compensated.</summary>
    ActivityCompensated = 256,

    /// <summary>One activity's compensation faulted; the rollback stops there.</summary>
    ActivityCompensationFailed = 512,

    /// <summary>Every event. This is the default for a subscription.</summary>
    All = Completed | Faulted | CompensationFailed | Terminated | Revised |
          ActivityCompleted | ActivityFaulted | ActivityCompensated | ActivityCompensationFailed
}

/// <summary>
/// The single message published to <see cref="RoutingSlipEvent"/>. <see cref="Kind"/> says
/// which event it is; the optional members are filled only when they apply to that kind.
/// </summary>
/// <param name="TrackingNumber">The routing slip this event belongs to.</param>
/// <param name="Kind">Which event this is.</param>
/// <param name="Timestamp">When the event happened (UTC).</param>
/// <param name="ActivityName">The activity involved. Null for slip-level events such as <c>Completed</c>.</param>
/// <param name="Variables">The routing slip variables.</param>
/// <param name="ArgumentsJson">The activity argument as JSON.</param>
/// <param name="DataJson">The activity log as JSON.</param>
/// <param name="ExceptionMessage">The failure, for faulted kinds.</param>
/// <param name="SkippedSteps">For <c>Terminated</c>: the arguments of the steps that were skipped, in order.</param>
/// <param name="PreviousSteps">For <c>Revised</c>: the steps that were left before the activity revised the itinerary.</param>
/// <param name="NewSteps">For <c>Revised</c>: the steps that are left after it, in order.</param>
public record RoutingSlipEvent(
    Guid TrackingNumber,
    RoutingSlipEventKind Kind,
    DateTime Timestamp,
    string ActivityName = null,
    IReadOnlyDictionary<string, object> Variables = null,
    string ArgumentsJson = null,
    string DataJson = null,
    string ExceptionMessage = null,
    IReadOnlyList<string> SkippedSteps = null,
    IReadOnlyList<string> PreviousSteps = null,
    IReadOnlyList<string> NewSteps = null);
