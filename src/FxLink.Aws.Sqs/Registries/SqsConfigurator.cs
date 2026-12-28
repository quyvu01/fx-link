using Amazon;

namespace FxLink.Aws.Sqs.Registries;

internal sealed class SqsConfigurator : ISqsConfigurator
{
    internal RegionEndpoint AwsRegionValue { get; private set; }
    internal ISqsCredential Credential { get; } = new SqsCredential();
    internal int MaxReceiveCountValue { get; private set; } = 5;
    internal int MaxConcurrentMessagesValue { get; private set; } = 10;
    internal TimeSpan? RequeueOnFailureDelayValue { get; private set; }
    internal Func<string, string, bool> AllowTransportHeaderValue { get; private set; }

    public void Region(RegionEndpoint region, Action<ISqsCredential> configure = null)
    {
        AwsRegionValue = region;
        configure?.Invoke(Credential);
    }

    public void MaxReceiveCount(int maxReceiveCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxReceiveCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxReceiveCount, 1000); // SQS RedrivePolicy's own limit
        MaxReceiveCountValue = maxReceiveCount;
    }

    public void MaxConcurrentMessages(int maxConcurrentMessages)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrentMessages, 1);
        MaxConcurrentMessagesValue = maxConcurrentMessages;
    }

    public void RequeueOnFailure(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(delay, TimeSpan.FromHours(12)); // SQS visibility timeout limit
        RequeueOnFailureDelayValue = delay;
    }

    public void AllowTransportHeader(Func<string, string, bool> allow)
    {
        ArgumentNullException.ThrowIfNull(allow);
        AllowTransportHeaderValue = allow;
    }
}
