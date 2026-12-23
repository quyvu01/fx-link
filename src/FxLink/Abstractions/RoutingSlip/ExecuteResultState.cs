namespace FxLink.Abstractions.RoutingSlip;

/// <summary>How an activity's execution ended, as the result it returned says.</summary>
public enum ExecuteResultState
{
    /// <summary>The activity did its work and the routing slip carries on with its next step.</summary>
    Completed,

    /// <summary>The activity faulted and the routing slip is rolled back.</summary>
    Faulted,

    /// <summary>
    /// The activity did its work and ends the routing slip there: the steps after it are skipped, and the slip completes.
    /// </summary>
    Terminated,
    Revised
}