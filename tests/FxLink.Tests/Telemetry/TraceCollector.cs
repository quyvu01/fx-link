using System.Collections.Concurrent;
using System.Diagnostics;
using FxLink.Telemetry;

namespace FxLink.Tests.Telemetry;

// Listens to FxLink's source (and the test's own) and keeps the activities that stopped. The source is static, so tests
// that run at the same time see each other's spans: a test starts a root activity of its own and reads the spans of
// that trace only.
internal sealed class TraceCollector : IDisposable
{
    private const string TestSourceName = "FxLink.Tests.Telemetry";

    // The listener of a collector is asked about every source made after it, this one included, while this field is still
    // being set: the callback therefore goes by the name and never by the field.
    internal static readonly ActivitySource TestSource = new(TestSourceName);

    private readonly ActivityListener _listener;
    private readonly ConcurrentQueue<Activity> _stopped = new();

    internal TraceCollector(bool listenToFxLink = true)
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == TestSourceName ||
                                       (listenToFxLink && source.Name == FxLinkTelemetry.SourceName),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _stopped.Enqueue
        };
        ActivitySource.AddActivityListener(_listener);
    }

    internal Activity[] Of(ActivityTraceId traceId) => [.. _stopped.Where(a => a.TraceId == traceId)];

    internal async Task<Activity[]> WaitForAsync(ActivityTraceId traceId, Func<Activity[], bool> done,
        int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            var spans = Of(traceId);
            if (done(spans)) return spans;
            await Task.Delay(25);
        }

        return Of(traceId);
    }

    public void Dispose() => _listener.Dispose();
}
