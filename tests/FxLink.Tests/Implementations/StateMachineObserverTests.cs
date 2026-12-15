using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Abstractions.StateMachine;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.Registries;
using FxLink.StateMachines;
using FxLink.Wrappers;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.Tests.Implementations;

public class StateMachineObserverTests
{
    public sealed record Start(Guid Id);

    public sealed record Ping(Guid Id);

    public sealed class OrderInstance : IStateMachineInstance
    {
        public Guid CorrelationId { get; set; }
        public string State { get; set; }
    }

    public sealed class PaymentInstance : IStateMachineInstance
    {
        public Guid CorrelationId { get; set; }
        public string State { get; set; }
    }

    public sealed class OrderStateMachine : StateMachine<OrderInstance>
    {
        public IState Running { get; private set; }
        public IEvent<Start> StartEvent { get; private set; }
        public IEvent<Ping> PingEvent { get; private set; }

        public OrderStateMachine()
        {
            Event(StartEvent, cfg => cfg.CorrelationId(x => x.Message.Id));
            Event(PingEvent, cfg =>
            {
                cfg.CorrelationId(x => x.Message.Id);
                cfg.OnMissingInstance(x => x.Discard());
            });
            Initially(When(StartEvent).TransitionTo(Running));
            During(Running, When(PingEvent).Then(_ => { }));
        }
    }

    // Consumes the same Start message as OrderStateMachine, with its own instance type.
    public sealed class PaymentStateMachine : StateMachine<PaymentInstance>
    {
        public IState Paying { get; private set; }
        public IEvent<Start> StartEvent { get; private set; }

        public PaymentStateMachine()
        {
            Event(StartEvent, cfg => cfg.CorrelationId(x => x.Message.Id));
            Initially(When(StartEvent).TransitionTo(Paying));
        }
    }

    public sealed record Change(string Observer, Guid Id, string Previous, string Current);

    private sealed class Recorder
    {
        public ConcurrentQueue<Change> Changes { get; } = [];
        private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task First => _first.Task;

        public Task Record(string observer, Guid id, IState previous, IState current)
        {
            Changes.Enqueue(new Change(observer, id, previous.Name, current.Name));
            _first.TrySetResult();
            return Task.CompletedTask;
        }
    }

    private sealed class OrderObserver(Recorder recorder) : IStateObserver<OrderInstance>
    {
        public Task StateChangeAsync(IStateMachineContext<OrderInstance> context, IState currentState,
            IState previousState, CancellationToken token = default) =>
            recorder.Record("order", context.Instance.CorrelationId, previousState, currentState);
    }

    private sealed class PaymentObserver(Recorder recorder) : IStateObserver<PaymentInstance>
    {
        public Task StateChangeAsync(IStateMachineContext<PaymentInstance> context, IState currentState,
            IState previousState, CancellationToken token = default) =>
            recorder.Record("payment", context.Instance.CorrelationId, previousState, currentState);
    }

    private sealed class ThrowingObserver : IStateObserver<OrderInstance>
    {
        public Task StateChangeAsync(IStateMachineContext<OrderInstance> context, IState currentState,
            IState previousState, CancellationToken token = default) =>
            throw new InvalidOperationException("observer failed");
    }

    private static ServiceProvider BuildProvider(Action<IStateMachineSetup> orderSetup = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Recorder>();
        services.AddFxLink(cfg =>
        {
            cfg.UseInMemory();
            cfg.AddStateMachines(machines =>
            {
                machines.Of<OrderStateMachine>(setup =>
                {
                    setup.InMemoryRepository();
                    if (orderSetup is null) setup.ConnectStateObserver<OrderObserver>();
                    else orderSetup(setup);
                });
                machines.Of<PaymentStateMachine>(setup => setup.ConnectStateObserver<PaymentObserver>());
            });
        });
        return services.BuildServiceProvider();
    }

    private static async Task RaiseAsync<TStateMachine, TMessage>(IServiceProvider provider, TMessage message,
        Guid id) where TStateMachine : IStateMachine where TMessage : class
    {
        await using var scope = provider.CreateAsyncScope();
        var context = new ConsumeContext<TMessage>(message, new HeaderBag(), id, requesterId: null);
        context.SetPayload(scope.ServiceProvider);
        context.SetPayload(new ConsumerContextWrapped(typeof(TStateMachine)));
        await scope.ServiceProvider.GetRequiredService<TStateMachine>().RaiseEventAsync(context);
    }

    [Fact]
    public async Task Observer_receives_the_previous_and_current_state_of_a_published_event()
    {
        await using var provider = BuildProvider();
        var recorder = provider.GetRequiredService<Recorder>();
        var id = Guid.NewGuid();

        await provider.GetRequiredService<IPublisher>().PublishAsync(new Start(id));
        await recorder.First.WaitAsync(TimeSpan.FromSeconds(5));

        recorder.Changes.ShouldContain(new Change("order", id, "Initial", "Running"));
    }

    [Fact]
    public async Task Each_state_machine_notifies_its_own_observers_for_a_shared_message()
    {
        await using var provider = BuildProvider();
        var id = Guid.NewGuid();

        await RaiseAsync<OrderStateMachine, Start>(provider, new Start(id), id);
        await RaiseAsync<PaymentStateMachine, Start>(provider, new Start(id), id);

        provider.GetRequiredService<Recorder>().Changes.ShouldBe(
        [
            new Change("order", id, "Initial", "Running"),
            new Change("payment", id, "Initial", "Paying")
        ]);
    }

    [Fact]
    public async Task A_discarded_message_neither_throws_nor_notifies()
    {
        await using var provider = BuildProvider();
        var id = Guid.NewGuid();

        await Should.NotThrowAsync(() => RaiseAsync<OrderStateMachine, Ping>(provider, new Ping(id), id));

        provider.GetRequiredService<Recorder>().Changes.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_event_that_keeps_the_state_does_not_notify()
    {
        await using var provider = BuildProvider();
        var id = Guid.NewGuid();
        await RaiseAsync<OrderStateMachine, Start>(provider, new Start(id), id);

        await RaiseAsync<OrderStateMachine, Ping>(provider, new Ping(id), id);

        provider.GetRequiredService<Recorder>().Changes.ShouldBe([new Change("order", id, "Initial", "Running")]);
    }

    [Fact]
    public async Task A_failing_observer_does_not_fail_the_event_or_skip_the_other_observers()
    {
        await using var provider = BuildProvider(setup =>
        {
            setup.ConnectStateObserver<ThrowingObserver>();
            setup.ConnectStateObserver<OrderObserver>();
        });
        var id = Guid.NewGuid();

        await Should.NotThrowAsync(() => RaiseAsync<OrderStateMachine, Start>(provider, new Start(id), id));

        provider.GetRequiredService<Recorder>().Changes.ShouldBe([new Change("order", id, "Initial", "Running")]);
    }
}
