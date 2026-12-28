using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace FxLink.Telemetry;

internal static class FxLinkMetrics
{
    internal static readonly Counter<long> Sent = FxLinkTelemetry.Meter.CreateCounter<long>(
        FxLinkTelemetry.Metrics.SentMessages, "{message}", "Messages a publisher attempted to send");

    internal static readonly Counter<long> Consumed = FxLinkTelemetry.Meter.CreateCounter<long>(
        FxLinkTelemetry.Metrics.ConsumedMessages, "{message}", "Messages a consumer was handed, by how handling ended");

    internal static readonly Histogram<double> PublishDuration = FxLinkTelemetry.Meter.CreateHistogram<double>(
        FxLinkTelemetry.Metrics.PublishDuration, "s", "How long a publish took");

    internal static readonly Histogram<double> ProcessDuration = FxLinkTelemetry.Meter.CreateHistogram<double>(
        FxLinkTelemetry.Metrics.ProcessDuration, "s", "How long a consumer took to handle a message");

    internal static readonly Counter<long> OutboxDispatched = FxLinkTelemetry.Meter.CreateCounter<long>(
        FxLinkTelemetry.Metrics.OutboxDispatched, "{message}", "Outbox messages the dispatcher tried, by result");

    internal static readonly Histogram<double> OutboxDispatchDuration = FxLinkTelemetry.Meter.CreateHistogram<double>(
        FxLinkTelemetry.Metrics.OutboxDispatchDuration, "s", "How long the dispatcher took to send an outbox message");

    // Whether anything listens to the publish or consume instruments; the clock is only read when something does.
    internal static bool Measuring => PublishDuration.Enabled || ProcessDuration.Enabled || Sent.Enabled ||
                                      Consumed.Enabled;

    internal static long Start() => Stopwatch.GetTimestamp();

    internal static double SecondsSince(long start) => Stopwatch.GetElapsedTime(start).TotalSeconds;
}
