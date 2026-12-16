using System.Collections.Concurrent;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Exceptions;
using FxLink.Implementations.RoutingSlip;
using FxLink.Extensions;
using FxLink.Registries;
using FxLink.Wrappers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
        public string[] Events => [.. _events];
        public void Add(string value) => _events.Enqueue(value);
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
            return Task.FromResult(context.Completed(new LogB { Name = context.Argument.Name }));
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
            return Task.FromResult(recorder.CFaults
                ? context.Fault(new InvalidOperationException("C failed"))
                : context.Completed());
        }
    }

    private static ServiceProvider Build(Recorder recorder)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(recorder);
        services.AddFxLink(options =>
        {
            options.UseInMemory();
            options.AddRoutingSlip(cfg => cfg
                .AddActivity<ActivityA>()
                .AddActivity<ActivityB>()
                .AddActivity<ActivityC>());
        });
        return services.BuildServiceProvider();
    }

    private static Task RunAsync(ServiceProvider provider, bool includeC = true) =>
        provider.GetRequiredService<IRoutingSlipExecutor>().RunAsync(cfg =>
        {
            cfg.AddTrackingNumber(Guid.NewGuid());
            cfg.AddArgument(new StepA { Name = "a" });
            cfg.AddArgument(new StepB { Name = "b" });
            if (includeC) cfg.AddArgument(new StepC { Name = "c" });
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

    [Fact]
    public async Task A_routing_slip_without_a_tracking_number_is_rejected()
    {
        await using var provider = Build(new Recorder());

        await Should.ThrowAsync<RoutingSlipException.MissingTrackingNumber>(() =>
            provider.GetRequiredService<IRoutingSlipExecutor>()
                .RunAsync(cfg => cfg.AddArgument(new StepA { Name = "a" })));
    }

    [Fact]
    public async Task A_routing_slip_without_a_step_is_rejected()
    {
        await using var provider = Build(new Recorder());

        await Should.ThrowAsync<RoutingSlipException.EmptyItinerary>(() =>
            provider.GetRequiredService<IRoutingSlipExecutor>()
                .RunAsync(cfg => cfg.AddTrackingNumber(Guid.NewGuid())));
    }

    private static ConsumeContext<TMessage> ConsumeContextOf<TMessage>(TMessage message, Type consumerType,
        params ItineraryStep[] remaining) where TMessage : class
    {
        var headers = new HeaderBag();
        headers.Set(RoutingSlipHeaders.RemainingItineraryKey, remaining);
        headers.Set(RoutingSlipHeaders.TrackingNumberKey, Guid.NewGuid());
        var context = new ConsumeContext<TMessage>(message, headers, Guid.NewGuid(), null, DateTime.UtcNow, null, null,
            Guid.NewGuid());
        context.SetPayload(new ConsumerContextWrapped(consumerType));
        return context;
    }

    private static RoutingSlipConsumer<TMessage> ConsumerOf<TMessage>(ServiceProvider provider)
        where TMessage : class => new(provider, provider.GetRequiredService<IDynamicActivityRegistry>(),
        provider.GetRequiredService<ILogger<RoutingSlipConsumer<TMessage>>>());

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
}
