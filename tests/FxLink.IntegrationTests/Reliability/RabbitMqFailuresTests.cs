using System.Net.Sockets;
using FxLink.RabbitMq.Implementations;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Reliability;

// Needs no broker: which exceptions of the RabbitMQ client the outbox treats as the broker being gone.
[Trait("Guarantee", "Chaos")]
public class RabbitMqFailuresTests
{
    [Fact]
    public void A_connection_that_cannot_be_made_or_was_lost_is_an_outage()
    {
        RabbitMqFailures.IsBrokerUnavailable(new BrokerUnreachableException(new IOException("refused"))).ShouldBeTrue();
        RabbitMqFailures.IsBrokerUnavailable(new SocketException()).ShouldBeTrue();
        RabbitMqFailures.IsBrokerUnavailable(new TimeoutException()).ShouldBeTrue();
    }

    [Fact]
    public void A_network_error_underneath_another_exception_is_an_outage() =>
        RabbitMqFailures.IsBrokerUnavailable(new InvalidOperationException("publish failed", new IOException("reset")))
            .ShouldBeTrue();

    [Fact]
    public void An_unrelated_exception_is_not_an_outage() =>
        RabbitMqFailures.IsBrokerUnavailable(new InvalidDataException("malformed")).ShouldBeFalse();
}
