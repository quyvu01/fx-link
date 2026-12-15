using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Delegates;
using FxLink.Extensions;
using FxLink.InternalPipelineBehaviors;
using FxLink.BackgroundServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FxLink.Tests.InternalPipelineBehaviors;

public class PublishObserverPipelineBehaviorTests
{
    public sealed record Ping;

    private sealed class Observer(string failOn = null) : IPublishObserver
    {
        public List<string> Calls { get; } = [];
        public Exception Fault { get; private set; }

        public Task PrePublishAsync<T>(IPublishContext<T> context, CancellationToken token = default)
            where T : class => Record("pre");

        public Task PostPublishAsync<T>(IPublishContext<T> context, CancellationToken token = default)
            where T : class => Record("post");

        public Task PublishFaultAsync<T>(IPublishContext<T> context, Exception exception,
            CancellationToken token = default) where T : class
        {
            Fault = exception;
            return Record("fault");
        }

        private Task Record(string call)
        {
            Calls.Add(call);
            return call == failOn ? throw new InvalidOperationException("observer failed") : Task.CompletedTask;
        }
    }

    private static Task PublishAsync(Observer[] observers, PublisherHandlerDelegate next)
    {
        var collection = new ServiceCollection();
        foreach (var observer in observers) collection.AddSingleton<IPublishObserver>(observer);
        var services = collection.BuildServiceProvider();
        var context = new InternalPublishContext<Ping>(PublishContext.New(), new Ping());
        return new PublishObserverPipelineBehavior<Ping>(services).PublishAsync(context, next);
    }

    [Fact]
    public async Task Without_observers_the_message_is_just_published()
    {
        var published = 0;

        await PublishAsync([], _ =>
        {
            published++;
            return Task.CompletedTask;
        });

        published.ShouldBe(1);
    }

    [Fact]
    public async Task Observers_are_told_before_and_after_a_successful_publish()
    {
        var observer = new Observer();

        await PublishAsync([observer], _ => Task.CompletedTask);

        observer.Calls.ShouldBe(["pre", "post"]);
    }

    [Theory]
    [InlineData("pre")]
    [InlineData("post")]
    public async Task A_failing_observer_does_not_stop_or_fault_a_successful_publish(string failOn)
    {
        var observer = new Observer(failOn);
        var published = 0;

        await Should.NotThrowAsync(() => PublishAsync([observer], _ =>
        {
            published++;
            return Task.CompletedTask;
        }));

        published.ShouldBe(1);
        observer.Calls.ShouldBe(["pre", "post"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("fault")]
    public async Task The_publish_exception_reaches_the_caller_even_when_the_observer_fails(string failOn)
    {
        var observer = new Observer(failOn);
        var failure = new ApplicationException("broker down");

        var thrown = await Should.ThrowAsync<ApplicationException>(() => PublishAsync([observer], _ => throw failure));

        thrown.ShouldBeSameAs(failure);
        observer.Fault.ShouldBeSameAs(failure);
        observer.Calls.ShouldBe(["pre", "fault"]);
    }

    [Fact]
    public async Task Every_observer_is_called_even_when_an_earlier_one_fails()
    {
        var failing = new Observer("pre");
        var second = new Observer();

        await PublishAsync([failing, second], _ => Task.CompletedTask);

        second.Calls.ShouldBe(["pre", "post"]);
    }

    [Fact]
    public void The_context_given_to_behaviors_is_the_one_that_is_sent()
    {
        var original = PublishContext.New();
        var wrapped = new InternalPublishContext<Ping>(original, new Ping());

        wrapped.MessageId.ShouldBe(original.MessageId);
        wrapped.CorrelationId.ShouldBe(original.CorrelationId);
        wrapped.SentTime.ShouldBe(original.SentTime);
        wrapped.HostInfo.ShouldBeSameAs(original.HostInfo);
        wrapped.Headers.ShouldBeSameAs(original.Headers);
    }

    [Fact]
    public void Registering_keeps_every_observer_type_once()
    {
        var services = new ServiceCollection();
        services.AddFxLink(cfg =>
        {
            cfg.UseInMemory();
            cfg.AddPublishObserver<FirstObserver>();
            cfg.AddPublishObserver<SecondObserver>();
            cfg.AddPublishObserver<FirstObserver>();
        });

        services.Where(d => d.ServiceType == typeof(IPublishObserver))
            .Select(d => d.ImplementationType)
            .ShouldBe([typeof(FirstObserver), typeof(SecondObserver)]);
    }

    [Fact]
    public async Task A_registered_observer_sees_a_message_published_through_IPublisher()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Recorder>();
        services.AddFxLink(cfg =>
        {
            cfg.UseInMemory();
            cfg.AddPublishObserver<RecordingObserver>();
        });
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<IPublisher>().PublishAsync(new Ping());

        provider.GetRequiredService<Recorder>().Calls.ShouldBe(["pre:Ping", "post:Ping"]);
    }

    public sealed class StoringBehavior<TMessage>(Recorder recorder) : IPublisherPipelineBehavior<TMessage>
        where TMessage : class
    {
        public Task PublishAsync(IPublishContext<TMessage> context, PublisherHandlerDelegate next,
            CancellationToken token = default)
        {
            recorder.Calls.Add("stored");
            return Task.CompletedTask; // like the Outbox: never reaches the broker
        }
    }

    public sealed class PassingBehavior<TMessage>(Recorder recorder) : IPublisherPipelineBehavior<TMessage>
        where TMessage : class
    {
        public Task PublishAsync(IPublishContext<TMessage> context, PublisherHandlerDelegate next,
            CancellationToken token = default)
        {
            recorder.Calls.Add("custom");
            return next.Invoke(token);
        }
    }

    private static async Task<List<string>> PublishThroughAsync(Type behavior)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Recorder>();
        services.AddFxLink(cfg =>
        {
            cfg.UseInMemory();
            cfg.AddPublishObserver<RecordingObserver>();
            cfg.AddPublisherPipelineBehaviors(c => c.Of(behavior));
        });
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<IPublisher>().PublishAsync(new Ping());

        return provider.GetRequiredService<Recorder>().Calls;
    }

    [Fact]
    public async Task The_observer_runs_inside_the_behaviors_the_caller_adds()
    {
        var calls = await PublishThroughAsync(typeof(PassingBehavior<>));

        calls.ShouldBe(["custom", "pre:Ping", "post:Ping"]);
    }

    [Fact]
    public async Task The_observer_is_not_told_about_a_message_a_behavior_keeps_from_the_broker()
    {
        var calls = await PublishThroughAsync(typeof(StoringBehavior<>));

        calls.ShouldBe(["stored"]);
    }

    public sealed class PingConsumer : IConsumer<Ping>
    {
        public Task ConsumeAsync(IConsumeContext<Ping> context, CancellationToken token = default) =>
            Task.CompletedTask;
    }

    [Fact]
    public async Task With_the_outbox_the_observer_is_told_when_the_dispatcher_sends_not_when_it_is_stored()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Recorder>();
        services.AddFxLink(cfg =>
        {
            cfg.UseInMemory();
            cfg.AddPublishObserver<RecordingObserver>();
            cfg.AddConsumer<PingConsumer>();
            cfg.UseOutbox(c =>
            {
                c.InMemoryOutbox();
                c.DispatcherOptions(o => o.PollInterval = TimeSpan.FromMilliseconds(20));
            });
        });
        await using var provider = services.BuildServiceProvider();
        var recorder = provider.GetRequiredService<Recorder>();

        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IPublisher>().PublishAsync(new Ping());

        recorder.Calls.ShouldBeEmpty(); // only stored so far, the dispatcher has not started

        var dispatcher = provider.GetServices<IHostedService>().OfType<OutboxDispatcherWorker>().Single();
        await dispatcher.StartAsync(CancellationToken.None);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (recorder.Calls.Count < 2 && DateTime.UtcNow < deadline) await Task.Delay(20);
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
        }

        recorder.Calls.ShouldBe(["pre:Ping", "post:Ping"]);
    }

    public sealed class Recorder
    {
        public List<string> Calls { get; } = [];
    }

    private class NoopObserver : IPublishObserver
    {
        public virtual Task PrePublishAsync<T>(IPublishContext<T> context, CancellationToken token = default)
            where T : class => Task.CompletedTask;

        public virtual Task PostPublishAsync<T>(IPublishContext<T> context, CancellationToken token = default)
            where T : class => Task.CompletedTask;

        public Task PublishFaultAsync<T>(IPublishContext<T> context, Exception exception,
            CancellationToken token = default) where T : class => Task.CompletedTask;
    }

    private sealed class FirstObserver : NoopObserver;

    private sealed class SecondObserver : NoopObserver;

    private sealed class RecordingObserver(Recorder recorder) : NoopObserver
    {
        public override Task PrePublishAsync<T>(IPublishContext<T> context, CancellationToken token = default)
        {
            recorder.Calls.Add($"pre:{typeof(T).Name}");
            return Task.CompletedTask;
        }

        public override Task PostPublishAsync<T>(IPublishContext<T> context, CancellationToken token = default)
        {
            recorder.Calls.Add($"post:{typeof(T).Name}");
            return Task.CompletedTask;
        }
    }
}
