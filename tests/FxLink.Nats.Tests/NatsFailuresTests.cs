using System.Net.Sockets;
using FxLink.Nats.Implementations;
using NATS.Client.Core;
using Shouldly;
using Xunit;

namespace FxLink.Nats.Tests;

public class NatsFailuresTests
{
    [Fact]
    public void A_lost_connection_or_an_unanswered_request_is_an_outage()
    {
        NatsFailures.IsBrokerUnavailable(new NatsConnectionFailedException("not open")).ShouldBeTrue();
        NatsFailures.IsBrokerUnavailable(new NatsNoRespondersException()).ShouldBeTrue();
        NatsFailures.IsBrokerUnavailable(new NatsNoReplyException()).ShouldBeTrue();
        NatsFailures.IsBrokerUnavailable(new SocketException()).ShouldBeTrue();
        NatsFailures.IsBrokerUnavailable(new TimeoutException()).ShouldBeTrue();
    }

    [Fact]
    public void A_network_error_underneath_another_exception_is_an_outage() =>
        NatsFailures.IsBrokerUnavailable(new InvalidOperationException("publish failed", new IOException("reset")))
            .ShouldBeTrue();

    [Fact]
    public void A_message_the_server_refuses_is_not_an_outage() =>
        NatsFailures.IsBrokerUnavailable(new NatsPayloadTooLargeException("too large")).ShouldBeFalse();

    [Fact]
    public void An_unrelated_exception_is_not_an_outage() =>
        NatsFailures.IsBrokerUnavailable(new InvalidDataException("malformed")).ShouldBeFalse();
}
