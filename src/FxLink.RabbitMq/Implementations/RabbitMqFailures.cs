using System.Net.Sockets;
using RabbitMQ.Client.Exceptions;

namespace FxLink.RabbitMq.Implementations;

// What a failed RabbitMQ send says about the broker: whether it cannot be reached, or the message is at fault.
internal static class RabbitMqFailures
{
    public static bool IsBrokerUnavailable(Exception exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            if (ex is BrokerUnreachableException or ConnectFailureException or AlreadyClosedException
                or SocketException or IOException or TimeoutException)
                return true;
        }

        return false;
    }
}
