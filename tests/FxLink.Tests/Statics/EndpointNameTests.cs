using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Registries;
using FxLink.Registries.Implementations;
using FxLink.Statics;
using Shouldly;
using Xunit;

namespace FxLink.Tests.Statics;

public class EndpointNameTests
{
    public sealed class Plain : IConsumer<string>
    {
        public Task ConsumeAsync(IConsumeContext<string> context, CancellationToken token = default) =>
            Task.CompletedTask;
    }

    private static IConsumerEndpointConfigurator Configure(Action<IReceiveEndpointConfigurator> options)
    {
        var configurator = new ConsumerConfigurator<Plain>();
        configurator.ReceiveEndpoint(new Uri("queue:orders"), options);
        return ((AbstractConsumerConfigurator)configurator).GetConfigurator<IConsumerEndpointConfigurator>(typeof(Plain));
    }

    [Theory]
    [InlineData("queue:orders", "orders")]
    [InlineData("queue:fxlink.temporary.echo", "fxlink.temporary.echo")]
    [InlineData("rabbitmq://host/orders", "orders")]
    public void The_name_is_the_path_of_the_address(string address, string expected) =>
        EndpointName.Of(new Uri(address)).ShouldBe(expected);

    [Fact]
    public void An_endpoint_is_kept_unless_AutoDeleteOnIdle_is_called()
    {
        var endpoint = Configure(_ => { });

        endpoint.IsAutoDelete.ShouldBeFalse();
        EndpointName.IdleTimeoutOf(endpoint).ShouldBeNull();
        EndpointName.IdleTimeoutOf(null).ShouldBeNull();
    }

    [Fact]
    public void AutoDeleteOnIdle_without_a_time_leaves_the_time_to_the_default()
    {
        var endpoint = Configure(e => e.AutoDeleteOnIdle());

        endpoint.IsAutoDelete.ShouldBeTrue();
        endpoint.DeleteOnIdleTime.ShouldBeNull();
        EndpointName.IdleTimeoutOf(endpoint).ShouldBe(IInstanceConsumer.EndpointIdleTimeout);
    }

    [Fact]
    public void AutoDeleteOnIdle_with_a_time_uses_it()
    {
        var endpoint = Configure(e => e.AutoDeleteOnIdle(TimeSpan.FromMinutes(20)));

        endpoint.IsAutoDelete.ShouldBeTrue();
        EndpointName.IdleTimeoutOf(endpoint).ShouldBe(TimeSpan.FromMinutes(20));
    }
}
