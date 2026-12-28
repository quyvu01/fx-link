using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.Registries;
using FxLink.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FxLink.Tests.Telemetry;

// Tracing and metrics end to end over the in-memory transport: a trace goes on from the publisher through the consumer,
// through the retries and the outbox, and through the requester, the routing slips and the state machines.
public class TracingTests
{
    public sealed record Ping(string Value);

    public sealed record Quarrel(string Value);

    public sealed record Stored(string Value);

    public sealed record Question(string Value);

    public sealed record Answer(string Value);

    public sealed record Counted(string Value);

    public sealed class Recorder
    {
        public ConcurrentQueue<string> Seen { get; } = new();
        public ConcurrentQueue<string> TraceParents { get; } = new();
        public int QuarrelAttempts;
    }

    public sealed class PingConsumer(Recorder recorder) : IConsumer<Ping>
    {
        public Task ConsumeAsync(IConsumeContext<Ping> context, CancellationToken token = default)
        {
            recorder.TraceParents.Enqueue(context.Headers.Get<string>(MessagingConstants.Headers.TraceParentKey));
            recorder.Seen.Enqueue(context.Message.Value);
            return Task.CompletedTask;
        }
    }

    public sealed class CountedConsumer(Recorder recorder) : IConsumer<Counted>
    {
        public Task ConsumeAsync(IConsumeContext<Counted> context, CancellationToken token = default)
        {
            recorder.Seen.Enqueue(context.Message.Value);
            return Task.CompletedTask;
        }
    }

    public sealed class StoredConsumer(Recorder recorder) : IConsumer<Stored>
    {
        public Task ConsumeAsync(IConsumeContext<Stored> context, CancellationToken token = default)
        {
            recorder.Seen.Enqueue(context.Message.Value);
            return Task.CompletedTask;
        }
    }

    // Fails the first delivery and is fine with the second.
    public sealed class QuarrelConsumer(Recorder recorder) : IConsumer<Quarrel>
    {
        public Task ConsumeAsync(IConsumeContext<Quarrel> context, CancellationToken token = default)
        {
            if (Interlocked.Increment(ref recorder.QuarrelAttempts) == 1)
                throw new InvalidOperationException("first delivery fails");
            recorder.Seen.Enqueue(context.Message.Value);
            return Task.CompletedTask;
        }
    }

    public sealed class QuarrelDefinition : ConsumerDefinition<QuarrelConsumer>
    {
        public override void Configure(IConsumerConfigurator<QuarrelConsumer> options) =>
            options.UseMessageRetry(r => r.Intervals(TimeSpan.FromMilliseconds(50)));
    }

    public sealed class QuestionConsumer : IConsumer<Question>
    {
        public Task ConsumeAsync(IConsumeContext<Question> context, CancellationToken token = default) =>
            context.ResponseAsync(new Answer(context.Message.Value), token);
    }

    private static ServiceProvider Build(Action<IConfigurator> configure, out Recorder recorder)
    {
        var shared = new Recorder();
        recorder = shared;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(shared);
        services.AddFxLink(options =>
        {
            options.UseInMemory();
            configure(options);
        });
        return services.BuildServiceProvider();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(25);
    }

    [Fact]
    public async Task A_message_goes_on_with_the_trace_of_its_publisher_through_the_consumer()
    {
        using var traces = new TraceCollector();
        await using var provider = Build(o => o.AddConsumer<PingConsumer>(), out var recorder);
        using var root = TraceCollector.TestSource.StartActivity("request");

        await provider.GetRequiredService<IPublisher>().PublishAsync(new Ping("a"));
        await WaitUntilAsync(() => recorder.Seen.Count == 1);
        var spans = await traces.WaitForAsync(root.TraceId, s => s.Any(a => a.Kind == ActivityKind.Consumer));

        var publish = spans.Single(a => a.Kind == ActivityKind.Producer);
        var consume = spans.Single(a => a.Kind == ActivityKind.Consumer);
        publish.ParentId.ShouldBe(root.Id);
        consume.ParentSpanId.ShouldBe(publish.SpanId);
        publish.DisplayName.ShouldBe("Ping publish");
        consume.DisplayName.ShouldBe("Ping process");
        consume.GetTagItem(FxLinkTelemetry.Tags.MessagingSystem).ShouldBe(FxLinkTelemetry.Systems.InMemory);
        consume.GetTagItem(FxLinkTelemetry.Tags.MessagingDestinationName).ShouldBe("Ping");
        consume.GetTagItem(FxLinkTelemetry.Tags.Consumer).ShouldBe(typeof(PingConsumer).FullName);
        consume.GetTagItem(FxLinkTelemetry.Tags.Outcome).ShouldBe(FxLinkTelemetry.Outcomes.Success);
        publish.GetTagItem(FxLinkTelemetry.Tags.MessagingSystem).ShouldBe(FxLinkTelemetry.Systems.InMemory);
    }

    [Fact]
    public async Task The_trace_context_travels_in_the_headers_of_the_message()
    {
        using var traces = new TraceCollector();
        await using var provider = Build(o => o.AddConsumer<PingConsumer>(), out var recorder);
        using var root = TraceCollector.TestSource.StartActivity("request");

        await provider.GetRequiredService<IPublisher>().PublishAsync(new Ping("a"));
        await WaitUntilAsync(() => recorder.Seen.Count == 1);
        var spans = await traces.WaitForAsync(root.TraceId, s => s.Any(a => a.Kind == ActivityKind.Producer));

        var publish = spans.Single(a => a.Kind == ActivityKind.Producer);
        recorder.TraceParents.Single().ShouldBe(publish.Id);
    }

    [Fact]
    public async Task Baggage_of_the_publisher_reaches_the_consumer_span()
    {
        using var traces = new TraceCollector();
        await using var provider = Build(o => o.AddConsumer<PingConsumer>(), out var recorder);
        using var root = TraceCollector.TestSource.StartActivity("request");
        root.AddBaggage("tenant", "acme");

        await provider.GetRequiredService<IPublisher>().PublishAsync(new Ping("a"));
        await WaitUntilAsync(() => recorder.Seen.Count == 1);
        var spans = await traces.WaitForAsync(root.TraceId, s => s.Any(a => a.Kind == ActivityKind.Consumer));

        spans.Single(a => a.Kind == ActivityKind.Consumer).GetBaggageItem("tenant").ShouldBe("acme");
    }

    [Fact]
    public async Task A_trace_of_the_application_goes_on_through_the_message_when_nothing_listens_to_FxLink()
    {
        using var traces = new TraceCollector(listenToFxLink: false);
        await using var provider = Build(o => o.AddConsumer<PingConsumer>(), out var recorder);
        using var root = TraceCollector.TestSource.StartActivity("request");

        await provider.GetRequiredService<IPublisher>().PublishAsync(new Ping("a"));
        await WaitUntilAsync(() => recorder.Seen.Count == 1);

        // No span of FxLink's, but the message still carries the context of the application, for whoever reads it.
        recorder.TraceParents.Single().ShouldBe(root.Id);
        traces.Of(root.TraceId).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_failed_delivery_ends_as_a_failure_and_its_retry_goes_on_with_the_same_trace()
    {
        using var traces = new TraceCollector();
        await using var provider = Build(o =>
        {
            o.AddConsumer<QuarrelConsumer>();
            o.AddConsumerDefinition<QuarrelDefinition>();
        }, out var recorder);
        using var root = TraceCollector.TestSource.StartActivity("request");

        await provider.GetRequiredService<IPublisher>().PublishAsync(new Quarrel("a"));
        await WaitUntilAsync(() => recorder.Seen.Count == 1);
        var spans = await traces.WaitForAsync(root.TraceId, s => s.Count(a => a.Kind == ActivityKind.Consumer) == 2);

        var consumes = spans.Where(a => a.Kind == ActivityKind.Consumer).OrderBy(a => a.StartTimeUtc).ToArray();
        var first = consumes[0];
        var second = consumes[1];
        first.Status.ShouldBe(ActivityStatusCode.Error);
        first.GetTagItem(FxLinkTelemetry.Tags.Outcome).ShouldBe(FxLinkTelemetry.Outcomes.Retry);
        first.Events.ShouldContain(e => e.Name == "exception");
        var retry = spans.Single(a => a.Kind == ActivityKind.Producer && a.ParentSpanId == first.SpanId);
        retry.GetTagItem(FxLinkTelemetry.Tags.DeliveryKind).ShouldBe(MessagingConstants.DeliveryKinds.Retry);
        second.ParentSpanId.ShouldBe(retry.SpanId);
        second.GetTagItem(FxLinkTelemetry.Tags.RetryCount).ShouldBe(1);
        second.GetTagItem(FxLinkTelemetry.Tags.Outcome).ShouldBe(FxLinkTelemetry.Outcomes.Success);
    }

    [Fact]
    public async Task A_trace_runs_through_the_outbox_from_the_request_to_the_consumer()
    {
        using var traces = new TraceCollector();
        await using var provider = Build(o =>
        {
            o.UseOutbox(c =>
            {
                c.InMemoryOutbox();
                c.DispatcherOptions(d => d.PollInterval = TimeSpan.FromMilliseconds(50));
            });
            o.AddConsumer<StoredConsumer>();
        }, out var recorder);
        using var root = TraceCollector.TestSource.StartActivity("request");

        // Stored by the request, which then ends: the dispatcher sends it later, with nothing current.
        await provider.GetRequiredService<IPublisher>().PublishAsync(new Stored("a"));
        root.Stop();
        Activity.Current = null;
        var worker = provider.GetServices<IHostedService>().First(s => s.GetType().Name == "OutboxDispatcherWorker");
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => recorder.Seen.Count == 1);
            var spans = await traces.WaitForAsync(root.TraceId, s => s.Any(a => a.Kind == ActivityKind.Consumer));

            var enqueue = spans.Single(a => a.Kind == ActivityKind.Producer && a.DisplayName == "Stored enqueue");
            var dispatch = spans.Single(a => a.DisplayName == "outbox dispatch");
            var send = spans.Single(a => a.Kind == ActivityKind.Producer && a.DisplayName == "Stored publish");
            var consume = spans.Single(a => a.Kind == ActivityKind.Consumer);
            enqueue.ParentId.ShouldBe(root.Id);
            enqueue.GetTagItem(FxLinkTelemetry.Tags.OutboxEnqueued).ShouldBe(true);
            dispatch.ParentSpanId.ShouldBe(enqueue.SpanId);
            dispatch.GetTagItem(FxLinkTelemetry.Tags.OutboxResult).ShouldBe("dispatched");
            send.ParentSpanId.ShouldBe(dispatch.SpanId);
            consume.ParentSpanId.ShouldBe(send.SpanId);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_request_is_the_parent_of_the_consumer_that_answers_it()
    {
        using var traces = new TraceCollector();
        await using var provider = Build(o => o.AddConsumer<QuestionConsumer>(), out _);
        using var root = TraceCollector.TestSource.StartActivity("request");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var answer = await provider.GetRequiredService<IRequester<Question>>()
            .RequestAsync<Answer>(new Question("q"), cts.Token);
        answer.Message.Value.ShouldBe("q");
        var spans = await traces.WaitForAsync(root.TraceId, s => s.Any(a => a.Kind == ActivityKind.Consumer));

        var request = spans.Single(a => a.Kind == ActivityKind.Client);
        var consume = spans.Single(a => a.Kind == ActivityKind.Consumer);
        request.DisplayName.ShouldBe("Question request");
        request.ParentId.ShouldBe(root.Id);
        consume.ParentSpanId.ShouldBe(request.SpanId);
    }

    [Fact]
    public async Task Metrics_count_what_is_sent_and_consumed_and_how_long_it_took()
    {
        var sent = new ConcurrentBag<(long Value, string System, string Outcome)>();
        var consumed = new ConcurrentBag<(long Value, string System, string Outcome)>();
        var durations = new ConcurrentBag<double>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == FxLinkTelemetry.MeterName) l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            if (!Of(tags, FxLinkTelemetry.Tags.MessageType, out var type) || type != typeof(Counted).FullName) return;
            Of(tags, FxLinkTelemetry.Tags.MessagingSystem, out var system);
            Of(tags, FxLinkTelemetry.Tags.Outcome, out var outcome);
            (instrument.Name == FxLinkTelemetry.Metrics.SentMessages ? sent : consumed).Add((value, system, outcome));
        });
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            if (instrument.Name == FxLinkTelemetry.Metrics.ProcessDuration &&
                Of(tags, FxLinkTelemetry.Tags.MessageType, out var type) && type == typeof(Counted).FullName)
                durations.Add(value);
        });
        listener.Start();
        await using var provider = Build(o => o.AddConsumer<CountedConsumer>(), out var recorder);

        await provider.GetRequiredService<IPublisher>().PublishAsync(new Counted("a"));
        await WaitUntilAsync(() => recorder.Seen.Count == 1 && !consumed.IsEmpty && !durations.IsEmpty);

        sent.ShouldHaveSingleItem().ShouldBe((1, FxLinkTelemetry.Systems.InMemory, null));
        consumed.ShouldHaveSingleItem()
            .ShouldBe((1, FxLinkTelemetry.Systems.InMemory, FxLinkTelemetry.Outcomes.Success));
        durations.ShouldHaveSingleItem().ShouldBeGreaterThanOrEqualTo(0);
    }

    private static bool Of(ReadOnlySpan<KeyValuePair<string, object>> tags, string key, out string value)
    {
        foreach (var tag in tags)
            if (tag.Key == key)
            {
                value = tag.Value as string;
                return true;
            }

        value = null;
        return false;
    }
}
