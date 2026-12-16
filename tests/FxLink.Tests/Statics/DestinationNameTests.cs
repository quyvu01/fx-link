using FxLink.Entities;
using FxLink.Exceptions;
using FxLink.Registries.Implementations;
using FxLink.Statics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FxLink.Tests.Statics;

public class DestinationNameTests
{
    [Theory]
    [InlineData("queue:reverse-inventory-args", "queue-reverse-inventory-args")]
    [InlineData("rabbitmq://Host.Example/Orders/Reverse", "rabbitmq-host-example-orders-reverse")]
    [InlineData("rabbitmq://HOST.example/orders", "rabbitmq-host-example-orders")]
    [InlineData("plain name", "plain-name")]
    [InlineData("a///b", "a-b")]
    public void Normalize_gives_a_name_every_transport_accepts(string destination, string expected) =>
        Assert.Equal(expected, DestinationName.Normalize(destination));

    [Fact]
    public void Scheme_and_host_ignore_case()
    {
        Assert.Equal(DestinationName.Normalize("RabbitMQ://Host/q"), DestinationName.Normalize("rabbitmq://host/q"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("///")]
    public void Normalize_rejects_a_destination_with_nothing_usable(string destination) =>
        Assert.ThrowsAny<ArgumentException>(() => DestinationName.Normalize(destination));

    [Fact]
    public void Of_reads_the_destination_of_an_addressed_message()
    {
        Assert.Equal("queue-a", DestinationName.Of(new DynamicRoutingMessage("queue:a", "{}")));
    }

    [Fact]
    public void Of_is_null_for_a_message_that_is_not_addressed()
    {
        Assert.Null(DestinationName.Of(new object()));
        Assert.Null(DestinationName.Of(new DynamicRoutingMessage("", "{}")));
    }

    [Fact]
    public void Destinations_that_differ_only_by_a_dot_or_a_dash_are_the_same_name()
    {
        Assert.Equal(DestinationName.Normalize("queue:a.b"), DestinationName.Normalize("queue:a-b"));
        var configurator = new RoutingSlipConfigurator(new ServiceCollection());
        configurator.AddActivity<ActivityA>(new Uri("queue:a.b"));
        Assert.Throws<RoutingSlipException.DuplicateDestination>(() =>
            configurator.AddActivity<ActivityB>(new Uri("queue:a-b")));
    }

    [Fact]
    public void Two_activities_cannot_share_a_destination()
    {
        var configurator = new RoutingSlipConfigurator(new ServiceCollection());
        configurator.AddActivity<ActivityA>(new Uri("queue:same"));
        var ex = Assert.Throws<RoutingSlipException.DuplicateDestination>(() =>
            configurator.AddActivity<ActivityB>(new Uri("queue:same")));
        Assert.Contains("queue:same", ex.Message);
    }

    [Fact]
    public void Registering_the_same_activity_again_is_not_a_duplicate()
    {
        var configurator = new RoutingSlipConfigurator(new ServiceCollection());
        configurator.AddActivity<ActivityA>(new Uri("queue:a"));
        configurator.AddActivity<ActivityA>(new Uri("queue:a"));
    }

    private sealed class ActivityA : FxLink.Abstractions.RoutingSlip.IExecuteActivity<Arg>
    {
        public Task<FxLink.Abstractions.RoutingSlip.IExecuteResult> ExecuteAsync(
            FxLink.Contexts.IExecuteContext<Arg> context, CancellationToken token = default) => throw new NotImplementedException();
    }

    private sealed class ActivityB : FxLink.Abstractions.RoutingSlip.IExecuteActivity<Arg>
    {
        public Task<FxLink.Abstractions.RoutingSlip.IExecuteResult> ExecuteAsync(
            FxLink.Contexts.IExecuteContext<Arg> context, CancellationToken token = default) => throw new NotImplementedException();
    }

    public sealed record Arg;
}
