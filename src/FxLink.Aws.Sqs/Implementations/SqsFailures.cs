using System.Net;
using System.Net.Sockets;
using Amazon.Runtime;

namespace FxLink.Aws.Sqs.Implementations;

// Which exceptions from the AWS SDK mean "AWS cannot be reached, is not coping or lacks what is sent to" and which mean
// "this request is wrong".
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

    // The topic or queue is not there (not provisioned yet, or removed). Waiting for it to come back keeps the message;
    // failing it would throw the message away over something an operator can put right.
    private static readonly HashSet<string> MissingEntityErrorCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "NotFound", "NotFoundException", "NonExistentQueue", "QueueDoesNotExist",
        "AWS.SimpleQueueService.NonExistentQueue"
    };

    public static bool IsBrokerUnavailable(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            switch (current)
            {
                case AmazonServiceException service:
                    // The service answered: a server-side failure, throttling or a missing topic or queue is
                    // something waiting can cure; any other 4xx (access denied, a bad request) is a mistake it cannot.
                    return (int)service.StatusCode >= 500 ||
                           service.StatusCode == HttpStatusCode.TooManyRequests ||
                           (service.ErrorCode is { } code &&
                            (TransientErrorCodes.Contains(code) || MissingEntityErrorCodes.Contains(code)));
                case HttpRequestException or SocketException or IOException or TimeoutException:
                    return true;
            }

        return false;
    }
}
