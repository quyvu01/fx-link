using System.Diagnostics;

namespace FxLink.Telemetry;

// How a delivery is going, kept on its context while it is consumed: the retry and the inbox tell it what happened to the
// message, and the behavior that started the span reads it back for the span and the metrics. The retry catches a
// failing consumer, so without this the span would end as a success.
internal sealed class ConsumeTelemetry(Activity activity)
{
    internal Activity Activity { get; } = activity;
    internal string Outcome { get; private set; } = FxLinkTelemetry.Outcomes.Success;
    internal Exception Error { get; private set; }

    internal void Failed(Exception exception, string outcome)
    {
        Error = exception;
        Outcome = outcome;
        Activity.RecordException(exception);
    }

    internal void Duplicate()
    {
        Outcome = FxLinkTelemetry.Outcomes.Duplicate;
        Activity?.AddEvent(new ActivityEvent("inbox.duplicate"));
    }
}
