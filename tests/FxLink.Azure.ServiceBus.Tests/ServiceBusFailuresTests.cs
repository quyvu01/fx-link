using System.IO;
using System.Net.Sockets;
using System.Net.WebSockets;
using Azure;
using Azure.Messaging.ServiceBus;
using FxLink.Azure.ServiceBus.Implementations;
using Shouldly;
using Xunit;

namespace FxLink.Azure.ServiceBus.Tests;

public class ServiceBusFailuresTests
{
    [Theory]
    [InlineData(ServiceBusFailureReason.ServiceCommunicationProblem)]
    [InlineData(ServiceBusFailureReason.ServiceTimeout)]
    [InlineData(ServiceBusFailureReason.ServiceBusy)]
    [InlineData(ServiceBusFailureReason.MessagingEntityNotFound)]
    [InlineData(ServiceBusFailureReason.MessagingEntityDisabled)]
    public void A_service_that_cannot_be_reached_is_busy_or_lacks_the_topic_is_an_outage(ServiceBusFailureReason reason) =>
        ServiceBusFailures.IsBrokerUnavailable(new ServiceBusException("down", reason)).ShouldBeTrue();

    [Theory]
    [InlineData(ServiceBusFailureReason.MessageSizeExceeded)]
    [InlineData(ServiceBusFailureReason.QuotaExceeded)]
    public void A_failure_of_the_message_itself_is_not_an_outage(ServiceBusFailureReason reason) =>
        ServiceBusFailures.IsBrokerUnavailable(new ServiceBusException("wrong", reason)).ShouldBeFalse();

    [Fact]
    public void A_network_error_underneath_another_exception_is_an_outage()
    {
        ServiceBusFailures.IsBrokerUnavailable(new InvalidOperationException("publish failed", new SocketException()))
            .ShouldBeTrue();
        ServiceBusFailures.IsBrokerUnavailable(new IOException("connection reset")).ShouldBeTrue();
    }

    [Fact]
    public void A_web_socket_error_is_an_outage() =>
        ServiceBusFailures.IsBrokerUnavailable(new WebSocketException("closed")).ShouldBeTrue();

    [Theory]
    [InlineData(404)]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(503)]
    public void A_management_call_that_is_throttled_failing_or_finds_no_entity_is_an_outage(int status) =>
        ServiceBusFailures.IsBrokerUnavailable(new RequestFailedException(status, "failed")).ShouldBeTrue();

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    public void A_management_call_that_was_refused_is_not_an_outage(int status) =>
        ServiceBusFailures.IsBrokerUnavailable(new RequestFailedException(status, "refused")).ShouldBeFalse();

    [Fact]
    public void Missing_permission_is_not_an_outage() =>
        ServiceBusFailures.IsBrokerUnavailable(new UnauthorizedAccessException()).ShouldBeFalse();

    [Fact]
    public void An_unrelated_exception_is_not_an_outage() =>
        ServiceBusFailures.IsBrokerUnavailable(new InvalidDataException("malformed")).ShouldBeFalse();
}
