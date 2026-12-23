using Amazon;
using Amazon.SQS;
using FxLink.Abstractions;
using FxLink.Aws.Sqs.Extensions;
using FxLink.IntegrationTests.Support;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

[Trait("Broker", "Sqs")]
public class SqsJobTwoInstancesTests
{
    private static async Task<string> FindLocalStackAsync()
    {
        foreach (var port in new[] { 4566, 4567 })
            if (await LocalBrokers.IsReachableAsync("localhost", port))
                return $"http://localhost:{port}";
        return null;
    }

    private static async Task RunAsync(Func<IPublisher, TwoInstanceJobs.Recorder, Task> body)
    {
        var serviceUrl = await FindLocalStackAsync() ??
                         throw new InvalidOperationException("LocalStack (SNS and SQS) is not reachable on 4566 or 4567.");

        using var sqs = new AmazonSQSClient("test", "test", new AmazonSQSConfig { ServiceURL = serviceUrl });
        // Start from an empty account area: messages left by an earlier run would be consumed again.
        foreach (var url in (await sqs.ListQueuesAsync("fxlink-implementations-jobservice")).QueueUrls ?? [])
            await sqs.DeleteQueueAsync(url);
        var queuesBefore = (await sqs.ListQueuesAsync("")).QueueUrls ?? [];

        await TwoInstanceJobs.RunAsync(o =>
        {
            o.AddSqs(c => c.Region(RegionEndpoint.USEast1, credential =>
            {
                credential.AccessKeyId("test");
                credential.SecretAccessKey("test");
                credential.ServiceUrl(serviceUrl);
            }));
            o.UseSqsDelayScheduler();
        }, body);

        // Only the shared queues stay behind: neither instance's own queues nor the reply queues.
        var added = ((await sqs.ListQueuesAsync("")).QueueUrls ?? []).Except(queuesBefore).ToArray();
        added.ShouldNotContain(url => url.Contains("startjobconsumer") || url.Contains("checkjobattempt") ||
                                      url.Contains("cancelrunning") || url.Contains("reply-"));
    }

    [Fact]
    public Task Every_job_runs_once_on_the_instance_that_got_its_slot() =>
        RunAsync(TwoInstanceJobs.EveryJobRunsOnceAsync);

    [Fact]
    public Task Cancel_reaches_the_instance_that_runs_the_job() =>
        RunAsync(TwoInstanceJobs.CancelReachesTheRunningInstanceAsync);
}
