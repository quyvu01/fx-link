using System.Net.Sockets;
using Azure.Messaging.ServiceBus;

namespace FxLink.Azure.ServiceBus.Implementations;

// Which exceptions from the Service Bus client mean "the service cannot be reached or is not coping" and which mean "this
// message is wrong". The client already retries what it considers transient; what still reaches the caller after those
// retries is an outage, not a message to give up on.
internal static class ServiceBusFailures
{
    public static bool IsBrokerUnavailable(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            switch (current)
            {
                case ServiceBusException serviceBus:
                    return serviceBus.IsTransient || serviceBus.Reason is
                        ServiceBusFailureReason.ServiceCommunicationProblem or
                        ServiceBusFailureReason.ServiceTimeout or
                        ServiceBusFailureReason.ServiceBusy;
                case SocketException or IOException or TimeoutException:
                    return true;
            }

        return false;
    }
}
