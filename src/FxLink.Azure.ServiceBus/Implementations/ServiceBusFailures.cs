using System.Net.Sockets;
using System.Net.WebSockets;
using Azure;
using Azure.Messaging.ServiceBus;

namespace FxLink.Azure.ServiceBus.Implementations;

// Which exceptions from the Service Bus client mean "the service cannot be reached, is not coping or lacks what is sent
// to" and which mean "this message is wrong". The client already retries what it considers transient; what still reaches
// the caller after those retries is an outage, not a message to give up on. A topic that is missing or disabled is one
// too: it can be put right without touching the message, and failing the message would throw it away for good.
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
                        ServiceBusFailureReason.ServiceBusy or
                        ServiceBusFailureReason.MessagingEntityNotFound or
                        ServiceBusFailureReason.MessagingEntityDisabled;
                case RequestFailedException request:
                    // The management API: throttled, failing, or the entity is not there.
                    return request.Status is 404 or 408 or 429 or >= 500;
                case WebSocketException or SocketException or IOException or TimeoutException:
                    return true;
            }

        return false;
    }
}
