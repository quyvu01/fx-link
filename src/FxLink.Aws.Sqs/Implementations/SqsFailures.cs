using System.Net;
using System.Net.Sockets;
using Amazon.Runtime;

namespace FxLink.Aws.Sqs.Implementations;

// Which exceptions from the AWS SDK mean "AWS cannot be reached or is not coping" and which mean "this request is wrong".
// SQS and SNS are HTTP APIs, so there is no connection whose state could be read; the exception is all there is.
internal static class SqsFailures
{
    // Error codes AWS uses for throttling and for a service that is busy or failing.
    private static readonly HashSet<string> TransientErrorCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "RequestThrottled", "Throttling", "ThrottlingException", "ThrottledException", "TooManyRequestsException",
        "ServiceUnavailable", "InternalFailure", "InternalError", "RequestTimeout", "RequestTimeoutException",
        "SlowDown", "RequestExpired"
    };

    public static bool IsBrokerUnavailable(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            switch (current)
            {
                case AmazonServiceException service:
                    // The service answered: only a server-side failure or throttling is its problem, a 4xx such as
                    // access denied or a missing queue is a mistake that waiting does not fix.
                    return (int)service.StatusCode >= 500 ||
                           service.StatusCode == HttpStatusCode.TooManyRequests ||
                           (service.ErrorCode is { } code && TransientErrorCodes.Contains(code));
                case HttpRequestException or SocketException or IOException or TimeoutException:
                    return true;
            }

        return false;
    }
}
