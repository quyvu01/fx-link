using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Exceptions;
using FxLink.Implementations.RoutingSlip;
using FxLink.Extensions;
using FxLink.Wrappers;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.Tests.RoutingSlips;

// A routing slip over the in-memory transport: activities that complete, one that faults, and compensations that
// succeed or fail.
public class RoutingSlipEndToEndTests
{
    public sealed class StepA
    {
        public string Name { get; set; }
    }

    public sealed class StepB
    {
        public string Name { get; set; }
    }

    public sealed class StepC
    {
        public string Name { get; set; }
    }

    public sealed class StepD
    {
        public string Name { get; set; }
    }

    public sealed class LogA
    {
        public string Name { get; set; }
    }

    public sealed class LogB
    {
        public string Name { get; set; }
    }

    public sealed class Recorder
    {
        private readonly ConcurrentQueue<string> _events = new();
        public bool BFailsToCompensate { get; set; }
        public bool CFaults { get; set; } = true;
        public bool BTerminates { get; set; }
        public bool CTerminates { get; set; }

        // What B does with the steps after it: "insert" puts D in front of them, "replace" leaves D alone, "empty" none.
        public string BRevision { get; set; }

        // C adds D after the steps it has left, of which there are none.
        public bool CRevises { get; set; }
        public string[] Events => [.. _events];
        public void Add(string value) => _events.Enqueue(value);

        private readonly ConcurrentQueue<RoutingSlipEvent> _slipEvents = new();
        public RoutingSlipEvent[] SlipEvents => [.. _slipEvents];
        public void Add(RoutingSlipEvent value) => _slipEvents.Enqueue(value);
    }

    public sealed class EventRecorder(Recorder recorder) : IConsumer<RoutingSlipEvent>
    {
        public Task ConsumeAsync(IConsumeContext<RoutingSlipEvent> context, CancellationToken token = default)
        {
            recorder.Add(context.Message);
            return Task.CompletedTask;
        }
    }

    public sealed class ActivityA(Recorder recorder) : IExecuteActivity<StepA, LogA>
    {
        public Task<IExecuteResult<LogA>> ExecuteAsync(IExecuteContext<StepA, LogA> context,
            CancellationToken token = default)
        {
            recorder.Add("execute A");
            return Task.FromResult(context.Completed(new LogA { Name = context.Argument.Name }));
        }

        public Task<ICompensatedResult> CompensateAsync(ICompensateContext<LogA> context,
            CancellationToken token = default)
        {
            recorder.Add("compensate A");
            return Task.FromResult(context.Compensated());
        }
    }

    public sealed class ActivityB(Recorder recorder) : IExecuteActivity<StepB, LogB>
    {
        public Task<IExecuteResult<LogB>> ExecuteAsync(IExecuteContext<StepB, LogB> context,
            CancellationToken token = default)
        {
            recorder.Add("execute B");
            var log = new LogB { Name = context.Argument.Name };
            if (recorder.BRevision is { } revision)
                return Task.FromResult(context.ReviseItinerary(log, itinerary =>
                {
                    if (revision == "empty") return;
                    itinerary.AddActivity(new StepD { Name = "d" });
                    if (revision == "insert")
                        itinerary.AddVariable("route", "express").AddActivitiesFromSourceItinerary();
                }));
            return Task.FromResult(recorder.BTerminates ? context.Terminate() : context.Completed(log));
        }

        public Task<ICompensatedResult> CompensateAsync(ICompensateContext<LogB> context,
            CancellationToken token = default)
        {
            recorder.Add("compensate B");
            return Task.FromResult(recorder.BFailsToCompensate
                ? context.Fault(new InvalidOperationException("cannot undo B"))
                : context.Compensated());
        }
    }

    public sealed class ActivityC(Recorder recorder) : IExecuteActivity<StepC>
    {
        public Task<IExecuteResult> ExecuteAsync(IExecuteContext<StepC> context, CancellationToken token = default)
        {
            recorder.Add("execute C");
            if (recorder.CTerminates) return Task.FromResult(context.Terminate());
            if (recorder.CRevises)
                return Task.FromResult(context.ReviseItinerary(itinerary => itinerary
                    .AddActivitiesFromSourceItinerary().AddActivity(new StepD { Name = "d" })));
            return Task.FromResult(recorder.CFaults
                ? context.Fault(new InvalidOperationException("C failed"))
                : context.Completed());
        }
    }

    public sealed class ActivityD(Recorder recorder) : IExecuteActivity<StepD>
    {
        public Task<IExecuteResult> ExecuteAsync(IExecuteContext<StepD> context, CancellationToken token = default)
        {
            recorder.Add("execute D");
            return Task.FromResult(context.Completed());
        }
    }

    private static ServiceProvider Build(Recorder recorder, Uri alphaUri = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(recorder);
        services.AddFxLink(options =>
        {
            options.UseInMemory();
            options.AddConsumer<EventRecorder>();
            options.AddRoutingSlip(cfg =>
            {
                if (alphaUri is null) cfg.AddActivity<ActivityA>();
                else cfg.AddActivity<ActivityA>(alphaUri);
                cfg.AddActivity<ActivityB>().AddActivity<ActivityC>().AddActivity<ActivityD>();
            });
        });
        return services.BuildServiceProvider();
    }

    private static Task RunAsync(ServiceProvider provider, bool includeC = true, bool subscribe = false,
        RoutingSlipEventKind events = RoutingSlipEventKind.All, Guid? tracking = null) =>
        provider.GetRequiredService<IRoutingSlipExecutor>().RunAsync(cfg =>
        {
            cfg.AddTrackingNumber(tracking ?? Guid.NewGuid());
            if (subscribe) cfg.AddSubscription(events);
            cfg.AddActivity(new StepA { Name = "a" });
            cfg.AddActivity(new StepB { Name = "b" });
            if (includeC) cfg.AddActivity(new StepC { Name = "c" });
        });

    private static async Task<string[]> WaitForAsync(Recorder recorder, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (recorder.Events.Length < count && DateTime.UtcNow < deadline) await Task.Delay(20);
        await Task.Delay(200); // anything that should not happen would have by now
        return recorder.Events;
    }

    [Fact]
    public async Task Every_step_runs_in_order_when_nothing_faults()
    {
        var recorder = new Recorder { CFaults = false };
        await using var provider = Build(recorder);

        await RunAsync(provider);

        (await WaitForAsync(recorder, 3)).ShouldBe(["execute A", "execute B", "execute C"]);
    }

    [Fact]
    public async Task A_faulted_step_compensates_the_earlier_steps_in_reverse_order()
    {
        var recorder = new Recorder();
        await using var provider = Build(recorder);

        await RunAsync(provider);

        (await WaitForAsync(recorder, 5)).ShouldBe(
            ["execute A", "execute B", "execute C", "compensate B", "compensate A"]);
    }

    [Fact]
    public async Task A_compensation_that_fails_stops_the_rollback()
    {
        var recorder = new Recorder { BFailsToCompensate = true };
        await using var provider = Build(recorder);

        await RunAsync(provider);

        // B could not be undone, so A is not compensated.
        (await WaitForAsync(recorder, 4)).ShouldBe(["execute A", "execute B", "execute C", "compensate B"]);
    }

    private static async Task<RoutingSlipEventKind[]> WaitForEventsAsync(Recorder recorder, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (recorder.SlipEvents.Length < count && DateTime.UtcNow < deadline) await Task.Delay(20);
        await Task.Delay(200); // anything that should not be sent would have been by now
        return [.. recorder.SlipEvents.Select(e => e.Kind)];
    }

    [Fact]
    public async Task A_slip_that_completes_tells_its_subscription_about_every_step_and_the_end()
    {
        var recorder = new Recorder { CFaults = false };
        await using var provider = Build(recorder);
        var tracking = Guid.NewGuid();

        await RunAsync(provider, subscribe: true, tracking: tracking);

        (await WaitForEventsAsync(recorder, 4)).ShouldBe(
            [RoutingSlipEventKind.ActivityCompleted, RoutingSlipEventKind.ActivityCompleted,
                RoutingSlipEventKind.ActivityCompleted, RoutingSlipEventKind.Completed], ignoreOrder: true);
        var events = recorder.SlipEvents;
        events.ShouldAllBe(e => e.TrackingNumber == tracking);
        events.Where(e => e.Kind == RoutingSlipEventKind.ActivityCompleted).Select(e => e.ActivityName)
            .ShouldBe(["ActivityA", "ActivityB", "ActivityC"], ignoreOrder: true);
        events.Single(e => e.ActivityName == "ActivityA").ArgumentsJson.ShouldContain("\"a\"");
        events.Single(e => e.ActivityName == "ActivityA").DataJson.ShouldContain("\"a\"");
        events.Single(e => e.Kind == RoutingSlipEventKind.Completed).ActivityName.ShouldBeNull();
    }

    [Fact]
    public async Task A_faulted_slip_tells_its_subscription_about_the_fault_every_compensation_and_the_end()
    {
        var recorder = new Recorder();
        await using var provider = Build(recorder);

        await RunAsync(provider, subscribe: true);

        (await WaitForEventsAsync(recorder, 6)).ShouldBe(
            [RoutingSlipEventKind.ActivityCompleted, RoutingSlipEventKind.ActivityCompleted,
                RoutingSlipEventKind.ActivityFaulted, RoutingSlipEventKind.ActivityCompensated,
                RoutingSlipEventKind.ActivityCompensated, RoutingSlipEventKind.Faulted], ignoreOrder: true);
        recorder.SlipEvents.Single(e => e.Kind == RoutingSlipEventKind.ActivityFaulted).ExceptionMessage
            .ShouldBe("C failed");
    }

    [Fact]
    public async Task A_failed_compensation_tells_its_subscription_and_the_rollback_ends_there()
    {
        var recorder = new Recorder { BFailsToCompensate = true };
        await using var provider = Build(recorder);

        await RunAsync(provider, subscribe: true);

        (await WaitForEventsAsync(recorder, 5)).ShouldBe(
            [RoutingSlipEventKind.ActivityCompleted, RoutingSlipEventKind.ActivityCompleted,
                RoutingSlipEventKind.ActivityFaulted, RoutingSlipEventKind.ActivityCompensationFailed,
                RoutingSlipEventKind.CompensationFailed], ignoreOrder: true);
        recorder.SlipEvents.Single(e => e.Kind == RoutingSlipEventKind.ActivityCompensationFailed).ExceptionMessage
            .ShouldBe("cannot undo B");
    }

    [Fact]
    public async Task An_activity_with_a_log_that_terminates_skips_the_rest_and_the_slip_still_completes()
    {
        var recorder = new Recorder { BTerminates = true };
        await using var provider = Build(recorder);

        await RunAsync(provider, subscribe: true);

        // C never runs and nothing is compensated: a terminated slip did not fail.
        (await WaitForAsync(recorder, 3)).ShouldBe(["execute A", "execute B"]);
        (await WaitForEventsAsync(recorder, 4)).ShouldBe(
            [RoutingSlipEventKind.ActivityCompleted, RoutingSlipEventKind.ActivityCompleted,
                RoutingSlipEventKind.Terminated, RoutingSlipEventKind.Completed], ignoreOrder: true);
        var terminated = recorder.SlipEvents.Single(e => e.Kind == RoutingSlipEventKind.Terminated);
        terminated.ActivityName.ShouldBe("ActivityB");
        terminated.SkippedSteps.ShouldBe([nameof(StepC)]);
        recorder.SlipEvents.Select(e => e.ActivityName).ShouldContain("ActivityB");
    }

    [Fact]
    public async Task An_activity_without_a_log_that_terminates_ends_the_slip_the_same_way()
    {
        var recorder = new Recorder { CTerminates = true };
        await using var provider = Build(recorder);

        await RunAsync(provider, subscribe: true);

        (await WaitForAsync(recorder, 3)).ShouldBe(["execute A", "execute B", "execute C"]);
        (await WaitForEventsAsync(recorder, 5)).ShouldBe(
            [RoutingSlipEventKind.ActivityCompleted, RoutingSlipEventKind.ActivityCompleted,
                RoutingSlipEventKind.ActivityCompleted, RoutingSlipEventKind.Terminated,
                RoutingSlipEventKind.Completed], ignoreOrder: true);
        recorder.SlipEvents.Single(e => e.Kind == RoutingSlipEventKind.Terminated).SkippedSteps.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_terminated_slip_is_over_for_a_subscription_that_only_asked_for_the_end()
    {
        var recorder = new Recorder { BTerminates = true };
        await using var provider = Build(recorder);

        await RunAsync(provider, subscribe: true, events: RoutingSlipEventKind.Completed);

        (await WaitForEventsAsync(recorder, 1)).ShouldBe([RoutingSlipEventKind.Completed]);
    }

    [Fact]
    public async Task A_subscription_only_receives_the_kinds_it_asked_for()
    {
        var recorder = new Recorder { CFaults = false };
        await using var provider = Build(recorder);

        await RunAsync(provider, subscribe: true, events: RoutingSlipEventKind.Completed);

        (await WaitForEventsAsync(recorder, 1)).ShouldBe([RoutingSlipEventKind.Completed]);
    }

    [Fact]
    public async Task A_slip_without_a_subscription_sends_no_events()
    {
        var recorder = new Recorder { CFaults = false };
        await using var provider = Build(recorder);

        await RunAsync(provider);

        (await WaitForEventsAsync(recorder, 1)).ShouldBeEmpty();
        recorder.Events.ShouldBe(["execute A", "execute B", "execute C"]);
    }

    [Fact]
    public async Task A_routing_slip_without_a_tracking_number_is_rejected()
    {
        await using var provider = Build(new Recorder());

        await Should.ThrowAsync<RoutingSlipException.MissingTrackingNumber>(() =>
            provider.GetRequiredService<IRoutingSlipExecutor>()
                .RunAsync(cfg => cfg.AddActivity(new StepA { Name = "a" })));
    }

    [Fact]
    public async Task A_routing_slip_without_a_step_is_rejected()
    {
        await using var provider = Build(new Recorder());

        await Should.ThrowAsync<RoutingSlipException.EmptyItinerary>(() =>
            provider.GetRequiredService<IRoutingSlipExecutor>()
                .RunAsync(cfg => cfg.AddTrackingNumber(Guid.NewGuid())));
    }

    private static ConsumeContext<RoutingSlipMessageWrapped<TMessage>> ConsumeContextOf<TMessage>(TMessage message,
        Type consumerType, params ItineraryStep[] remaining) where TMessage : class =>
        ContextOf(new RoutingSlipMessageWrapped<TMessage>
        {
            Message = message, RemainingItineraries = remaining, ActivityLogs = [], Variables = new HeaderBag()
        }, consumerType);

    private static ConsumeContext<RoutingSlipMessageWrapped<TMessage>> ContextOf<TMessage>(
        RoutingSlipMessageWrapped<TMessage> wrapped, Type consumerType, RoutingSlipSubscription subscription = null)
        where TMessage : class
    {
        var headers = new HeaderBag();
        headers.Set(RoutingSlipHeaders.TrackingNumberKey, Guid.NewGuid());
        if (subscription is not null) headers.Set(RoutingSlipHeaders.SubscriptionKey, subscription);
        var context = new ConsumeContext<RoutingSlipMessageWrapped<TMessage>>(wrapped, headers, Guid.NewGuid(), null,
            DateTime.UtcNow, null, null, Guid.NewGuid());
        context.SetPayload(new ConsumerContextWrapped(consumerType));
        return context;
    }

    private static RoutingSlipActivityConsumer<TMessage> ConsumerOf<TMessage>(ServiceProvider provider)
        where TMessage : class => ActivatorUtilities.CreateInstance<RoutingSlipActivityConsumer<TMessage>>(provider);

    [Fact]
    public async Task A_next_step_whose_type_cannot_be_loaded_stops_the_slip_with_an_exception()
    {
        var recorder = new Recorder();
        await using var provider = Build(recorder);
        var context = ConsumeContextOf(new StepA { Name = "a" }, typeof(ActivityA),
            new ItineraryStep("Nowhere.Missing, Nowhere", "{}"));

        await Should.ThrowAsync<RoutingSlipException.UnknownArgumentType>(() =>
            ConsumerOf<StepA>(provider).ConsumeAsync(context));
    }

    [Fact]
    public async Task An_activity_that_cannot_run_the_argument_it_received_stops_the_slip_with_an_exception()
    {
        await using var provider = Build(new Recorder());
        var context = ConsumeContextOf(new StepA { Name = "a" }, typeof(ActivityB));

        await Should.ThrowAsync<RoutingSlipException.ActivityNotResolved>(() =>
            ConsumerOf<StepA>(provider).ConsumeAsync(context));
    }

    [Fact]
    public async Task A_message_that_leaves_out_the_state_of_the_slip_is_read_as_empty()
    {
        var recorder = new Recorder { CFaults = false };
        await using var provider = Build(recorder);
        var context = ContextOf(new RoutingSlipMessageWrapped<StepC> { Message = new StepC { Name = "c" } },
            typeof(ActivityC));

        await ConsumerOf<StepC>(provider).ConsumeAsync(context);

        recorder.Events.ShouldBe(["execute C"]);
    }

    [Fact]
    public async Task A_revision_does_not_change_the_variables_of_the_delivery_it_came_in_with()
    {
        var recorder = new Recorder { BRevision = "insert", CFaults = false };
        await using var provider = Build(recorder);
        var context = ConsumeContextOf(new StepB { Name = "b" }, typeof(ActivityB),
            new ItineraryStep(typeof(StepC).AssemblyQualifiedName, "{\"Name\":\"c\"}"));

        await ConsumerOf<StepB>(provider).ConsumeAsync(context);

        context.Message.Variables.Any(variable => variable.Key == "route").ShouldBeFalse();
    }

    [Fact]
    public async Task An_activity_registered_for_a_uri_still_runs_the_steps_sent_to_it_by_its_argument()
    {
        var alpha = new Uri("queue:alpha");
        var recorder = new Recorder { CFaults = false };
        await using var provider = Build(recorder, alpha);

        await provider.GetRequiredService<IRoutingSlipExecutor>().RunAsync(cfg =>
        {
            cfg.AddTrackingNumber(Guid.NewGuid());
            cfg.AddSubscription(RoutingSlipEventKind.Completed);
            cfg.AddActivity(new StepA { Name = "typed" });
            cfg.AddActivity(new StepB { Name = "b" });
            cfg.AddActivity(alpha, new StepA { Name = "addressed" });
        });

        (await WaitForAsync(recorder, 3)).ShouldBe(["execute A", "execute B", "execute A"]);
        (await WaitForEventsAsync(recorder, 1)).ShouldBe([RoutingSlipEventKind.Completed]);
    }

    [Fact]
    public async Task Slips_that_run_at_the_same_time_never_take_each_others_state()
    {
        const int slips = 30;
        var recorder = new Recorder { CFaults = false };
        await using var provider = Build(recorder);
        var trackingById = Enumerable.Range(0, slips).ToDictionary(id => id, _ => Guid.NewGuid());

        // Each slip is started from a scope of its own, as a request would start it.
        await Task.WhenAll(trackingById.Select(slip => Task.Run(async () =>
        {
            using var scope = provider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IRoutingSlipExecutor>().RunAsync(cfg =>
            {
                cfg.AddTrackingNumber(slip.Value);
                cfg.AddSubscription();
                cfg.AddVariable("id", slip.Key.ToString());
                cfg.AddActivity(new StepA { Name = $"a{slip.Key}" });
                cfg.AddActivity(new StepB { Name = $"b{slip.Key}" });
                cfg.AddActivity(new StepC { Name = $"c{slip.Key}" });
            });
        })));

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (recorder.SlipEvents.Count(e => e.Kind == RoutingSlipEventKind.Completed) < slips &&
               DateTime.UtcNow < deadline) await Task.Delay(50);
        await Task.Delay(300);

        var events = recorder.SlipEvents;
        events.Count(e => e.Kind == RoutingSlipEventKind.Completed).ShouldBe(slips);
        foreach (var slipEvent in events)
            slipEvent.Variables["id"].ToString()
                .ShouldBe(trackingById.Single(s => s.Value == slipEvent.TrackingNumber).Key.ToString());
        foreach (var (id, tracking) in trackingById)
        {
            var own = events.Where(e => e.TrackingNumber == tracking).ToArray();
            own.Count(e => e.Kind == RoutingSlipEventKind.ActivityCompleted).ShouldBe(3);
            own.Select(e => e.ArgumentsJson).Where(a => a is not null)
                .ShouldAllBe(a => a.Contains($"{id}\""), $"slip {id} ran an argument that is not its own");
        }
    }

    [Fact]
    public async Task A_terminated_slip_names_a_skipped_step_whose_type_cannot_be_loaded_by_its_stored_name()
    {
        var recorder = new Recorder { BTerminates = true };
        await using var provider = Build(recorder);
        var context = ContextOf(new RoutingSlipMessageWrapped<StepB>
        {
            Message = new StepB { Name = "b" }, ActivityLogs = [], Variables = new HeaderBag(),
            RemainingItineraries = [new ItineraryStep("Nowhere.Missing, Nowhere", "{}")]
        }, typeof(ActivityB), new RoutingSlipSubscription(RoutingSlipEventKind.Terminated));

        await ConsumerOf<StepB>(provider).ConsumeAsync(context);

        (await WaitForEventsAsync(recorder, 1)).ShouldBe([RoutingSlipEventKind.Terminated]);
        recorder.SlipEvents.Single().SkippedSteps.ShouldBe(["Nowhere.Missing, Nowhere"]);
    }

    [Fact]
    public async Task A_revised_slip_names_a_step_it_keeps_whose_type_cannot_be_loaded_by_its_stored_name()
    {
        var recorder = new Recorder { BRevision = "insert" };
        await using var provider = Build(recorder);
        var context = ContextOf(new RoutingSlipMessageWrapped<StepB>
        {
            Message = new StepB { Name = "b" }, ActivityLogs = [], Variables = new HeaderBag(),
            RemainingItineraries = [new ItineraryStep("Nowhere.Missing, Nowhere", "{}")]
        }, typeof(ActivityB), new RoutingSlipSubscription(RoutingSlipEventKind.Revised));

        await ConsumerOf<StepB>(provider).ConsumeAsync(context);

        (await WaitForEventsAsync(recorder, 1)).ShouldBe([RoutingSlipEventKind.Revised]);
        var revised = recorder.SlipEvents.Single();
        revised.PreviousSteps.ShouldBe(["Nowhere.Missing, Nowhere"]);
        revised.NewSteps.ShouldBe([nameof(StepD), "Nowhere.Missing, Nowhere"]);
    }

    [Fact]
    public async Task An_activity_can_put_steps_in_front_of_the_ones_that_are_left()
    {
        var recorder = new Recorder { BRevision = "insert", CFaults = false };
        await using var provider = Build(recorder);

        await RunAsync(provider, subscribe: true);

        (await WaitForAsync(recorder, 4)).ShouldBe(["execute A", "execute B", "execute D", "execute C"]);
        (await WaitForEventsAsync(recorder, 6)).ShouldBe(
            [RoutingSlipEventKind.ActivityCompleted, RoutingSlipEventKind.ActivityCompleted,
                RoutingSlipEventKind.Revised, RoutingSlipEventKind.ActivityCompleted,
                RoutingSlipEventKind.ActivityCompleted, RoutingSlipEventKind.Completed], ignoreOrder: true);
        var revised = recorder.SlipEvents.Single(e => e.Kind == RoutingSlipEventKind.Revised);
        revised.ActivityName.ShouldBe("ActivityB");
        revised.PreviousSteps.ShouldBe([nameof(StepC)]);
        revised.NewSteps.ShouldBe([nameof(StepD), nameof(StepC)]);
        revised.Variables["route"].ShouldBe("express");
    }

    [Fact]
    public async Task An_activity_can_replace_the_steps_that_are_left()
    {
        var recorder = new Recorder { BRevision = "replace" };
        await using var provider = Build(recorder);

        await RunAsync(provider, subscribe: true);

        // C is never run, so nothing faults.
        (await WaitForAsync(recorder, 4)).ShouldBe(["execute A", "execute B", "execute D"]);
        (await WaitForEventsAsync(recorder, 5)).ShouldBe(
            [RoutingSlipEventKind.ActivityCompleted, RoutingSlipEventKind.ActivityCompleted,
                RoutingSlipEventKind.Revised, RoutingSlipEventKind.ActivityCompleted,
                RoutingSlipEventKind.Completed], ignoreOrder: true);
        var revised = recorder.SlipEvents.Single(e => e.Kind == RoutingSlipEventKind.Revised);
        revised.PreviousSteps.ShouldBe([nameof(StepC)]);
        revised.NewSteps.ShouldBe([nameof(StepD)]);
    }

    [Fact]
    public async Task An_activity_that_revises_to_no_steps_ends_the_slip()
    {
        var recorder = new Recorder { BRevision = "empty" };
        await using var provider = Build(recorder);

        await RunAsync(provider, subscribe: true);

        (await WaitForAsync(recorder, 3)).ShouldBe(["execute A", "execute B"]);
        (await WaitForEventsAsync(recorder, 4)).ShouldBe(
            [RoutingSlipEventKind.ActivityCompleted, RoutingSlipEventKind.ActivityCompleted,
                RoutingSlipEventKind.Revised, RoutingSlipEventKind.Completed], ignoreOrder: true);
        recorder.SlipEvents.Single(e => e.Kind == RoutingSlipEventKind.Revised).NewSteps.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_step_that_faults_after_a_revision_compensates_the_activity_that_revised()
    {
        var recorder = new Recorder { BRevision = "insert" };
        await using var provider = Build(recorder);

        await RunAsync(provider);

        // B revised and completed, so it is undone like any other completed activity.
        (await WaitForAsync(recorder, 6)).ShouldBe(
            ["execute A", "execute B", "execute D", "execute C", "compensate B", "compensate A"]);
    }

    [Fact]
    public async Task An_activity_with_no_steps_left_can_still_add_to_the_itinerary()
    {
        var recorder = new Recorder { CRevises = true };
        await using var provider = Build(recorder);

        await RunAsync(provider, subscribe: true);

        (await WaitForAsync(recorder, 4)).ShouldBe(["execute A", "execute B", "execute C", "execute D"]);
        (await WaitForEventsAsync(recorder, 6)).ShouldContain(RoutingSlipEventKind.Completed);
        var revised = recorder.SlipEvents.Single(e => e.Kind == RoutingSlipEventKind.Revised);
        revised.PreviousSteps.ShouldBeEmpty();
        revised.NewSteps.ShouldBe([nameof(StepD)]);
    }

    [Fact]
    public async Task A_revision_is_over_for_a_subscription_that_did_not_ask_for_it()
    {
        var recorder = new Recorder { BRevision = "replace" };
        await using var provider = Build(recorder);

        await RunAsync(provider, subscribe: true, events: RoutingSlipEventKind.Completed);

        (await WaitForEventsAsync(recorder, 1)).ShouldBe([RoutingSlipEventKind.Completed]);
    }

    [Fact]
    public void An_itinerary_refuses_a_step_without_arguments_and_a_variable_without_a_key()
    {
        var itinerary = new ItineraryBuilder();

        Should.Throw<ArgumentNullException>(() => itinerary.AddActivity<StepD>(null));
        Should.Throw<ArgumentException>(() => itinerary.AddVariable(" ", "x"));
        var slip = new RoutingSlipBuilder();
        Should.Throw<ArgumentNullException>(() => slip.AddActivity<StepA>(null));
        Should.Throw<ArgumentException>(() => slip.AddVariable(null, "x"));
    }

    [Fact]
    public void The_steps_that_were_left_can_be_put_back_only_once()
    {
        var itinerary = new ItineraryBuilder();

        itinerary.AddActivitiesFromSourceItinerary().AddActivity(new StepD { Name = "d" })
            .AddActivitiesFromSourceItinerary();

        itinerary.ItinerarySteps.Count.ShouldBe(2);
    }
}
