using System.Net;
using System.Net.Sockets;
using Amazon.Runtime;
using FxLink.Aws.Sqs.Implementations;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Reliability;

// Needs no broker: which exceptions of the AWS SDK the outbox treats as an outage of AWS and which as a wrong request.
[Trait("Guarantee", "Chaos")]
public class SqsFailuresTests
{
    private static AmazonServiceException Service(HttpStatusCode status, string code = null) =>
        new("failed", null, ErrorType.Unknown, code, "request-id", status);

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, null)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null)]
    [InlineData(HttpStatusCode.TooManyRequests, null)]
    [InlineData(HttpStatusCode.BadRequest, "ThrottlingException")]
    [InlineData(HttpStatusCode.BadRequest, "RequestThrottled")]
    [InlineData(HttpStatusCode.BadRequest, "AWS.SimpleQueueService.NonExistentQueue")]
    [InlineData(HttpStatusCode.NotFound, "NotFound")]
    public void A_failing_throttling_or_missing_queue_or_topic_is_an_outage(HttpStatusCode status, string code) =>
        SqsFailures.IsBrokerUnavailable(Service(status, code)).ShouldBeTrue();

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "InvalidParameterValue")]
    [InlineData(HttpStatusCode.Forbidden, "AccessDenied")]
    public void A_request_the_service_refused_is_not_an_outage(HttpStatusCode status, string code) =>
        SqsFailures.IsBrokerUnavailable(Service(status, code)).ShouldBeFalse();

    [Fact]
    public void A_network_error_under_an_sdk_exception_is_an_outage()
    {
        SqsFailures.IsBrokerUnavailable(new AmazonClientException("cannot connect", new HttpRequestException("refused")))
            .ShouldBeTrue();
        SqsFailures.IsBrokerUnavailable(new AmazonClientException("reset", new IOException("reset", new SocketException())))
            .ShouldBeTrue();
    }

    [Fact]
    public void An_unrelated_exception_is_not_an_outage() =>
        SqsFailures.IsBrokerUnavailable(new InvalidDataException("malformed")).ShouldBeFalse();
}
