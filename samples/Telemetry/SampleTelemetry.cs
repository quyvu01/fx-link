using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Samples.Telemetry;

public static class SampleTelemetry
{
    /// <summary>
    /// Sends the traces and metrics of a service to an OpenTelemetry collector over OTLP (Jaeger in
    /// docker-compose.yml, UI on http://localhost:16686). FxLink makes its activities on the source and the meter
    /// named "FxLink"; listening to them is all it takes. The endpoint is OTEL_EXPORTER_OTLP_ENDPOINT, which defaults
    /// to http://localhost:4317.
    /// </summary>
    public static TBuilder AddSampleTelemetry<TBuilder>(this TBuilder builder, string serviceName)
        where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing => tracing
                .AddSource("FxLink")
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddOtlpExporter())
            .WithMetrics(metrics => metrics
                .AddMeter("FxLink")
                .AddAspNetCoreInstrumentation()
                .AddOtlpExporter());
        return builder;
    }
}
