using System.IO;
using System.Net.Sockets;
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
    public void A_service_that_cannot_be_reached_or_is_busy_is_an_outage(ServiceBusFailureReason reason) =>
        ServiceBusFailures.IsBrokerUnavailable(new ServiceBusException("down", reason)).ShouldBeTrue();

    [Theory]
    [InlineData(ServiceBusFailureReason.MessageSizeExceeded)]
    [InlineData(ServiceBusFailureReason.MessagingEntityNotFound)]
    [InlineData(ServiceBusFailureReason.QuotaExceeded)]
    public void A_failure_of_the_message_or_the_entity_is_not_an_outage(ServiceBusFailureReason reason) =>
        ServiceBusFailures.IsBrokerUnavailable(new ServiceBusException("wrong", reason)).ShouldBeFalse();

    [Fact]
    public void A_network_error_underneath_another_exception_is_an_outage()
    {
        ServiceBusFailures.IsBrokerUnavailable(new InvalidOperationException("publish failed", new SocketException()))
            .ShouldBeTrue();
        ServiceBusFailures.IsBrokerUnavailable(new IOException("connection reset")).ShouldBeTrue();
    }

    [Fact]
    public void An_unrelated_exception_is_not_an_outage() =>
        ServiceBusFailures.IsBrokerUnavailable(new InvalidDataException("malformed")).ShouldBeFalse();
}
