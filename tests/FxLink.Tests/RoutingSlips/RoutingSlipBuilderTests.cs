using System.Collections.Concurrent;
using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Extensions;
using FxLink.Implementations.RoutingSlip;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.Tests.RoutingSlips;

// How a slip and an itinerary are built: the variables set at once, and a step made from an anonymous object or for an
// address, with the steps and variables that come out of it running on a real slip.
public class RoutingSlipBuilderTests
{
    public sealed class First
    {
        public string Name { get; set; }
    }

    public sealed class Second
    {
        public string Name { get; set; }
        public int Count { get; set; }
    }

    public interface IThird
    {
        string Name { get; }
    }

    private static IEnumerable<KeyValuePair<string, object>> Pairs(params (string Key, object Value)[] pairs) =>
        pairs.Select(p => KeyValuePair.Create(p.Key, p.Value));

    private static object ValueOf(IHeaders headers, string key) => headers.First(h => h.Key == key).Value;

    [Fact]
    public void An_itinerary_sets_several_variables_and_replaces_the_one_of_the_same_key()
    {
        var itinerary = new ItineraryBuilder();
        itinerary.AddVariable("a", "old");

        var returned = itinerary.SetVariables(Pairs(("a", "new"), ("b", 2)));

        returned.ShouldBeSameAs(itinerary);
        ValueOf(itinerary.Variables, "a").ShouldBe("new");
        ValueOf(itinerary.Variables, "b").ShouldBe(2);
        itinerary.Variables.Count().ShouldBe(2);
    }

    [Fact]
    public void A_slip_sets_several_variables_and_replaces_the_one_of_the_same_key()
    {
        var slip = new RoutingSlipBuilder();
        slip.AddVariable("a", "old");

        var returned = slip.SetVariables(Pairs(("a", "new"), ("b", 2)));

        returned.ShouldBeSameAs(slip);
        ValueOf(slip.Headers, "a").ShouldBe("new");
        ValueOf(slip.Headers, "b").ShouldBe(2);
        slip.Headers.Count().ShouldBe(2);
    }

    [Fact]
    public void No_variables_change_nothing_and_a_missing_list_is_refused()
    {
        var itinerary = new ItineraryBuilder();
        var slip = new RoutingSlipBuilder();

        itinerary.SetVariables(Pairs());
        slip.SetVariables(Pairs());

        itinerary.Variables.ShouldBeEmpty();
        slip.Headers.ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => itinerary.SetVariables(null));
        Should.Throw<ArgumentNullException>(() => slip.SetVariables(null));
    }

    [Fact]
    public void A_variable_without_a_key_is_refused_after_the_ones_before_it_were_set()
    {
        var itinerary = new ItineraryBuilder();

        Should.Throw<ArgumentException>(() => itinerary.SetVariables(Pairs(("a", 1), (" ", 2), ("c", 3))));

        // Documented on the interface: it goes one by one, so the list is not all or nothing.
        ValueOf(itinerary.Variables, "a").ShouldBe(1);
        itinerary.Variables.Any(v => v.Key == "c").ShouldBeFalse();
    }

    [Fact]
    public void A_step_from_an_anonymous_object_is_a_step_of_the_type_asked_for()
    {
        var itinerary = new ItineraryBuilder();

        itinerary.AddActivity<Second>(new { Name = "x", Count = 3 });

        var step = itinerary.ItinerarySteps.ShouldHaveSingleItem().ShouldBeOfType<ItineraryStep>();
        step.AssemblyQualifiedName.ShouldBe(typeof(Second).AssemblyQualifiedName);
        using var json = JsonDocument.Parse(step.Json);
        json.RootElement.GetProperty("name").GetString().ShouldBe("x");
        json.RootElement.GetProperty("count").GetInt32().ShouldBe(3);
    }

    [Fact]
    public void A_step_from_an_anonymous_object_leaves_out_what_the_object_does_not_have()
    {
        var itinerary = new ItineraryBuilder();

        itinerary.AddActivity<Second>(new { Name = "x" });

        using var json = JsonDocument.Parse(itinerary.ItinerarySteps.Cast<ItineraryStep>().Single().Json);
        json.RootElement.GetProperty("count").GetInt32().ShouldBe(0);
    }

    [Fact]
    public void A_step_from_an_anonymous_object_can_be_a_contract_that_is_an_interface()
    {
        var itinerary = new ItineraryBuilder();

        itinerary.AddActivity<IThird>(new { Name = "x" });

        var step = itinerary.ItinerarySteps.Cast<ItineraryStep>().Single();
        step.AssemblyQualifiedName.ShouldBe(typeof(IThird).AssemblyQualifiedName);
        step.Json.ShouldContain("\"x\"");
    }

    [Fact]
    public void An_argument_of_the_type_of_the_step_is_added_by_the_builder_not_copied()
    {
        var itinerary = new ItineraryBuilder();
        var slip = new RoutingSlipBuilder();

        itinerary.AddActivity<First>(new First { Name = "typed" });
        slip.AddActivity<First>(new First { Name = "typed" });

        itinerary.ItinerarySteps.Cast<ItineraryStep>().Single().Json.ShouldContain("\"typed\"");
        slip.NextStep.ShouldBeNull(); // not built yet: the steps wait for the slip to be built
    }

    [Fact]
    public void A_step_for_an_address_carries_the_address_and_the_arguments()
    {
        var itinerary = new ItineraryBuilder();

        itinerary.AddActivity(new Uri("queue:payments"), new { Amount = 5 });

        var step = itinerary.ItinerarySteps.Cast<ItineraryStep>().Single();
        step.AssemblyQualifiedName.ShouldBe(typeof(DynamicRoutingMessage).AssemblyQualifiedName);
        step.Json.ShouldContain("queue:payments");
        step.Json.ShouldContain("Amount");
    }

    [Fact]
    public void A_step_for_an_address_refuses_a_missing_address_or_arguments()
    {
        var itinerary = new ItineraryBuilder();
        var slip = new RoutingSlipBuilder();

        Should.Throw<ArgumentNullException>(() => itinerary.AddActivity(null, new { A = 1 }));
        Should.Throw<ArgumentNullException>(() => itinerary.AddActivity(new Uri("queue:x"), null));
        Should.Throw<ArgumentNullException>(() => slip.AddActivity(null, new { A = 1 }));
        Should.Throw<ArgumentNullException>(() => slip.AddActivity(new Uri("queue:x"), null));
    }

    // What Second saw, and what the slip said, for the slip below.
    public sealed class Seen
    {
        public ConcurrentQueue<string> Names { get; } = new();
        public ConcurrentQueue<RoutingSlipEvent> Events { get; } = new();
    }

    public sealed class RevisingActivity : IExecuteActivity<First>
    {
        public Task<IExecuteResult> ExecuteAsync(IExecuteContext<First> context, CancellationToken token = default) =>
            Task.FromResult(context.ReviseItinerary(itinerary => itinerary
                .AddActivity<Second>(new { Name = "from " + context.Argument.Name, Count = 7 })
                .SetVariables(Pairs(("route", "express"), ("tier", 2)))));
    }

    public sealed class SecondActivity(Seen seen) : IExecuteActivity<Second>
    {
        public Task<IExecuteResult> ExecuteAsync(IExecuteContext<Second> context, CancellationToken token = default)
        {
            seen.Names.Enqueue($"{context.Argument.Name}/{context.Argument.Count}");
            return Task.FromResult(context.Completed());
        }
    }

    public sealed class EventRecorder(Seen seen) : IConsumer<RoutingSlipEvent>
    {
        public Task ConsumeAsync(IConsumeContext<RoutingSlipEvent> context, CancellationToken token = default)
        {
            seen.Events.Enqueue(context.Message);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_slip_runs_the_step_an_activity_made_from_an_anonymous_object_and_keeps_the_variables_it_set()
    {
        var seen = new Seen();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(seen);
        services.AddFxLink(options =>
        {
            options.UseInMemory();
            options.AddConsumer<EventRecorder>();
            options.AddRoutingSlip(cfg => cfg.AddActivity<RevisingActivity>().AddActivity<SecondActivity>());
        });
        await using var provider = services.BuildServiceProvider();

        await provider.GetRequiredService<IRoutingSlipExecutor>().RunAsync(cfg =>
        {
            cfg.AddTrackingNumber(Guid.NewGuid());
            cfg.AddSubscription();
            cfg.SetVariables(Pairs(("id", "slip-1"), ("route", "standard")));
            cfg.AddActivity(new First { Name = "first" });
        });

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!seen.Events.Any(e => e.Kind == RoutingSlipEventKind.Completed) && DateTime.UtcNow < deadline)
            await Task.Delay(25);
        seen.Names.ShouldBe(["from first/7"]);
        var completed = seen.Events.Single(e => e.Kind == RoutingSlipEventKind.Completed);
        // The ones of the slip stay, the one the activity set of the same key is replaced, and the others are added.
        completed.Variables["id"].ToString().ShouldBe("slip-1");
        completed.Variables["route"].ToString().ShouldBe("express");
        completed.Variables["tier"].ToString().ShouldBe("2");
    }
}
