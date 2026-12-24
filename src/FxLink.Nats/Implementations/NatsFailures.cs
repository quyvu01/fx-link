using System.Net.Sockets;
using NATS.Client.Core;
using NATS.Client.JetStream;

namespace FxLink.Nats.Implementations;

// What a failed NATS send says about the server: whether it cannot be reached (or what it publishes to is missing),
// or the message is at fault.
internal static class NatsFailures
{
    public static bool IsBrokerUnavailable(Exception exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            if (ex is NatsConnectionFailedException or NatsJSConnectionException or NatsNoRespondersException
                or NatsNoReplyException or NatsTimeoutException or NatsJSTimeoutException
                or NatsJSApiNoResponseException or NatsJSPublishNoResponseException
                or SocketException or IOException or TimeoutException)
                return true;

            // The stream (or its consumer) does not exist: nobody has provisioned it yet, or it was removed.
            if (ex is NatsJSApiException { Error.Code: 404 }) return true;
        }

        return false;
    }
}
