using System.Net.Sockets;
using System.Net.WebSockets;
using Azure;
using Azure.Messaging.ServiceBus;
using FxLink.Configurators;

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

    // The lock on a delivery is what lets it be settled. Once it has expired or the session is gone the broker has
    // already taken the delivery back.
    public static bool IsLockLost(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            if (current is ServiceBusException
                {
                    Reason: ServiceBusFailureReason.MessageLockLost or ServiceBusFailureReason.SessionLockLost
                        or ServiceBusFailureReason.MessageNotFound
                })
                return true;
        return false;
    }

    // The same headers a dead-lettered message carries on the other transports, so that the dead-letter queue says
    // what failed whichever way the message got there.
    public static Dictionary<string, object> FaultProperties(Exception exception)
    {
        const int max = 16383; // what an application property can hold
        static string Cut(string text) => text is { Length: > max } ? text[..max] : text ?? string.Empty;
        return new Dictionary<string, object>
        {
            [MessagingConstants.Headers.FaultTypeKey] = exception.GetType().FullName,
            [MessagingConstants.Headers.FaultMessageKey] = Cut(exception.Message),
            [MessagingConstants.Headers.FaultStackTraceKey] = Cut(exception.StackTrace)
        };
    }
}
