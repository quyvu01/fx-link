using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Registries;
using FxLink.Registries.Implementations;
using Shouldly;
using Xunit;

namespace FxLink.Tests.Statics;

public class ConsumerDestinationsTests
{
    public sealed class Plain;

    public sealed class SlipEventsConsumer : IConsumer<RoutingSlipEvent>
    {
        public Task ConsumeAsync(IConsumeContext<RoutingSlipEvent> context, CancellationToken token = default) =>
            Task.CompletedTask;
    }

    [Fact]
    public void A_consumer_can_be_given_a_destination_for_an_addressed_message()
    {
        var configurator = new ConsumerConfigurator<SlipEventsConsumer>();

        configurator.Destination<RoutingSlipEvent>(new Uri("queue:Slip-Events"));

        var option = ((AbstractConsumerConfigurator)configurator)
            .GetConfigurator<IConsumerDestinationOption>(typeof(RoutingSlipEvent));
        option.Destination.ShouldBe("queue-slip-events");
    }

    [Fact]
    public void A_message_that_is_not_addressed_cannot_be_given_a_destination()
    {
        var configurator = new ConsumerConfigurator<SlipEventsConsumer>();

        Should.Throw<InvalidOperationException>(() => configurator.Destination<Plain>(new Uri("queue:x")));
    }

    [Fact]
    public void A_destination_is_required()
    {
        var configurator = new ConsumerConfigurator<SlipEventsConsumer>();

        Should.Throw<ArgumentNullException>(() => configurator.Destination<RoutingSlipEvent>(null));
    }
}
