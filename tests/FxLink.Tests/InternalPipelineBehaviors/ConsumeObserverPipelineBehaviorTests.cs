using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Delegates;
using FxLink.Extensions;
using FxLink.InternalPipelineBehaviors;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.Tests.InternalPipelineBehaviors;

public class ConsumeObserverPipelineBehaviorTests
{
    public sealed record Ping;

    private sealed class Observer(string failOn = null) : IConsumeObserver
    {
        public List<string> Calls { get; } = [];
        public Exception Fault { get; private set; }

        public Task PreConsumeAsync<T>(IConsumeContext<T> context, CancellationToken token = default)
            where T : class => Record("pre");

        public Task PostConsumeAsync<T>(IConsumeContext<T> context, CancellationToken token = default)
            where T : class => Record("post");

        public Task ConsumeFaultAsync<T>(IConsumeContext<T> context, Exception exception,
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

    private static Task ConsumeAsync(Observer observer, ConsumerHandlerDelegate next) =>
        ConsumeAsync([observer], next);

    private static Task ConsumeAsync(Observer[] observers, ConsumerHandlerDelegate next)
    {
        var collection = new ServiceCollection();
        foreach (var observer in observers) collection.AddSingleton<IConsumeObserver>(observer);
        var services = collection.BuildServiceProvider();
        var context = new ConsumeContext<Ping>(new Ping(), new HeaderBag(), Guid.NewGuid(), requesterId: null);
        return new ConsumeObserverPipelineBehavior<Ping>(services).ConsumeAsync(context, next);
    }

    [Fact]
    public async Task Every_observer_is_called_even_when_an_earlier_one_fails()
    {
        var failing = new Observer("pre");
        var second = new Observer();

        await ConsumeAsync([failing, second], _ => Task.CompletedTask);

        second.Calls.ShouldBe(["pre", "post"]);
    }

    [Fact]
    public void Registering_keeps_every_observer_type_once()
    {
        var services = new ServiceCollection();
        services.AddFxLink(cfg =>
        {
            cfg.UseInMemory();
            cfg.AddConsumeObserver<FirstObserver>();
            cfg.AddConsumeObserver<SecondObserver>();
            cfg.AddConsumeObserver<FirstObserver>();
        });

        services.Where(d => d.ServiceType == typeof(IConsumeObserver))
            .Select(d => d.ImplementationType)
            .ShouldBe([typeof(FirstObserver), typeof(SecondObserver)]);
    }

    private class NoopObserver : IConsumeObserver
    {
        public virtual Task PreConsumeAsync<T>(IConsumeContext<T> context, CancellationToken token = default)
            where T : class => Task.CompletedTask;

        public virtual Task PostConsumeAsync<T>(IConsumeContext<T> context, CancellationToken token = default)
            where T : class => Task.CompletedTask;

        public Task ConsumeFaultAsync<T>(IConsumeContext<T> context, Exception exception,
            CancellationToken token = default) where T : class => Task.CompletedTask;
    }

    private sealed class FirstObserver : NoopObserver;

    private sealed class SecondObserver : NoopObserver;

    public sealed class Recorder
    {
        public List<string> Calls { get; } = [];
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class RecordingObserver(Recorder recorder) : NoopObserver
    {
        public override Task PreConsumeAsync<T>(IConsumeContext<T> context, CancellationToken token = default)
        {
            recorder.Calls.Add("pre");
            return Task.CompletedTask;
        }

        public override Task PostConsumeAsync<T>(IConsumeContext<T> context, CancellationToken token = default)
        {
            recorder.Calls.Add("post");
            recorder.Done.TrySetResult();
            return Task.CompletedTask;
        }
    }

    public sealed class PingConsumer(Recorder recorder) : IConsumer<Ping>
    {
        public Task ConsumeAsync(IConsumeContext<Ping> context, CancellationToken token = default)
        {
            recorder.Calls.Add("consumer");
            return Task.CompletedTask;
        }
    }

    // Stands in for the Inbox: it decides whether the message goes on.
    public sealed class GateBehavior<TMessage>(Recorder recorder) : IConsumerPipelineBehavior<TMessage>
        where TMessage : class
    {
        public static bool LetThrough { get; set; }

        public async Task ConsumeAsync(IConsumeContext<TMessage> context, ConsumerHandlerDelegate next,
            CancellationToken token = default)
        {
            recorder.Calls.Add("gate");
            if (LetThrough) await next.Invoke(token);
            else recorder.Done.TrySetResult();
        }
    }

    private static async Task<List<string>> ConsumeThroughGateAsync(bool letThrough)
    {
        GateBehavior<Ping>.LetThrough = letThrough;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Recorder>();
        services.AddFxLink(cfg =>
        {
            cfg.UseInMemory();
            cfg.AddConsumeObserver<RecordingObserver>();
            cfg.AddConsumer<PingConsumer>();
            cfg.AddConsumerPipelineBehaviors(c => c.Of(typeof(GateBehavior<>)));
        });
        await using var provider = services.BuildServiceProvider();
        var recorder = provider.GetRequiredService<Recorder>();
        await using var scope = provider.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<IPublisher>().PublishAsync(new Ping());
        await recorder.Done.Task.WaitAsync(TimeSpan.FromSeconds(5));

        return recorder.Calls;
    }

    [Fact]
    public async Task The_observer_runs_inside_the_behaviors_the_caller_adds()
    {
        var calls = await ConsumeThroughGateAsync(letThrough: true);

        calls.ShouldBe(["gate", "pre", "consumer", "post"]);
    }

    [Fact]
    public async Task The_observer_is_not_told_about_a_message_a_behavior_keeps_from_the_consumer()
    {
        var calls = await ConsumeThroughGateAsync(letThrough: false);

        calls.ShouldBe(["gate"]);
    }

    [Theory]
    [InlineData("pre")]
    [InlineData("post")]
    public async Task A_failing_observer_does_not_stop_or_fault_a_successful_consume(string failOn)
    {
        var observer = new Observer(failOn);
        var consumed = 0;

        await Should.NotThrowAsync(() => ConsumeAsync(observer, _ =>
        {
            consumed++;
            return Task.CompletedTask;
        }));

        consumed.ShouldBe(1);
        observer.Calls.ShouldBe(["pre", "post"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("fault")]
    public async Task The_consumer_exception_reaches_the_caller_even_when_the_observer_fails(string failOn)
    {
        var observer = new Observer(failOn);
        var failure = new ApplicationException("consumer failed");

        var thrown = await Should.ThrowAsync<ApplicationException>(() =>
            ConsumeAsync(observer, _ => throw failure));

        thrown.ShouldBeSameAs(failure);
        observer.Fault.ShouldBeSameAs(failure);
        observer.Calls.ShouldBe(["pre", "fault"]);
    }
}
