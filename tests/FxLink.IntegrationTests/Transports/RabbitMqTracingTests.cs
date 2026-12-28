using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using FxLink.Abstractions;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using FxLink.RabbitMq.Extensions;
using FxLink.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// One trace from the publisher to the consumer, across a real broker: the context travels in the message.
[Trait("Broker", "RabbitMq")]
public class RabbitMqTracingTests
{
    private const string TestSourceName = "FxLink.IntegrationTests.Tracing";
    private static readonly ActivitySource TestSource = new(TestSourceName);

    [Fact]
    public async Task A_trace_goes_on_from_the_publisher_to_the_consumer_over_RabbitMq()
    {
        await RabbitMqBroker.EnsureAsync();
        var vhost = $"fxlink-tracing-{Guid.NewGuid():N}";
        var escaped = Uri.EscapeDataString(vhost);
        using var http = new HttpClient { BaseAddress = new Uri(RabbitMqBroker.ManagementUrl) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            RabbitMqBroker.ManagementAuthorization);
        (await http.PutAsync($"/api/vhosts/{escaped}", new StringContent("{}", Encoding.UTF8, "application/json")))
            .EnsureSuccessStatusCode();
        (await http.PutAsync($"/api/permissions/{escaped}/guest",
                new StringContent("""{"configure":".*","write":".*","read":".*"}""", Encoding.UTF8,
                    "application/json")))
            .EnsureSuccessStatusCode();

        var stopped = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is FxLinkTelemetry.SourceName or TestSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Enqueue
        };
        ActivitySource.AddActivityListener(listener);

        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddFxLink(o =>
            {
                o.AddConsumer<RequeueProbeConsumer>();
                o.AddRabbitMq(c => c.Host(RabbitMqBroker.Host, vhost, RabbitMqBroker.AmqpPort));
            });
            await using var provider = services.BuildServiceProvider();
            var connector = provider.GetRequiredService<IMessageBrokerConnector>();
            using var cts = new CancellationTokenSource();
            var startTask = connector.StartAsync(cts.Token);
            try
            {
                await connector.WaitUntilReadyAsync(startTask);

                var id = Guid.NewGuid();
                using var root = TestSource.StartActivity("request");
                await using (var scope = provider.CreateAsyncScope())
                    await scope.ServiceProvider.GetRequiredService<IPublisher>()
                        .PublishAsync(new RequeueProbe { Id = id });

                await Polling.WaitUntilAsync(
                    () => stopped.Any(a => a.TraceId == root.TraceId && a.Kind == ActivityKind.Consumer),
                    TimeSpan.FromSeconds(30), pollMs: 100);

                var spans = stopped.Where(a => a.TraceId == root.TraceId).ToArray();
                var publish = spans.Single(a => a.Kind == ActivityKind.Producer);
                var consume = spans.Single(a => a.Kind == ActivityKind.Consumer);
                publish.ParentId.ShouldBe(root.Id);
                consume.ParentSpanId.ShouldBe(publish.SpanId);
                publish.GetTagItem(FxLinkTelemetry.Tags.MessagingSystem).ShouldBe(FxLinkTelemetry.Systems.RabbitMq);
                consume.GetTagItem(FxLinkTelemetry.Tags.MessagingSystem).ShouldBe(FxLinkTelemetry.Systems.RabbitMq);
                var exchange = publish.GetTagItem(FxLinkTelemetry.Tags.MessagingDestinationName).ShouldBeOfType<string>();
                exchange.ToLowerInvariant().ShouldContain("requeueprobe");
                consume.GetTagItem(FxLinkTelemetry.Tags.MessagingDestinationName).ShouldBe(exchange);
            }
            finally
            {
                await cts.CancelAsync();
                try
                {
                    await connector.StopAsync();
                    await startTask;
                }
                catch
                {
                }
            }
        }
        finally
        {
            await http.DeleteAsync($"/api/vhosts/{escaped}");
        }
    }
}
