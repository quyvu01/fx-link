using Amazon;
using FxLink.Abstractions;
using FxLink.Aws.Sqs.Extensions;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// A queue is asked for as many messages as there are places: with MaxConcurrentMessages(2), six messages are handled
// two at a time, and a place is used again as soon as its message is done. Against the isolated LocalStack container.
[Trait("Broker", "Sqs")]
public class SqsMaxConcurrentMessagesTests
{
    public sealed class ThrottledJob
    {
        public Guid Id { get; init; }
    }

    public sealed class ThrottledJobConsumer : IConsumer<ThrottledJob>
    {
        private static int _running;
        private static int _peak;
        private static int _done;

        public static int Peak => Volatile.Read(ref _peak);
        public static int Done => Volatile.Read(ref _done);

        public async Task ConsumeAsync(IConsumeContext<ThrottledJob> context, CancellationToken token = default)
        {
            var now = Interlocked.Increment(ref _running);
            int seen;
            while (now > (seen = Volatile.Read(ref _peak)))
                if (Interlocked.CompareExchange(ref _peak, now, seen) == seen) break;

            await Task.Delay(TimeSpan.FromSeconds(1), token);
            Interlocked.Decrement(ref _running);
            Interlocked.Increment(ref _done);
        }
    }

    [Fact]
    public async Task Messages_are_handled_no_more_at_a_time_than_MaxConcurrentMessages_allows()
    {
        await SqsBroker.EnsureAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(o =>
        {
            o.AddConsumer<ThrottledJobConsumer>();
            o.AddSqs(c =>
            {
                c.Region(RegionEndpoint.USEast1, credential =>
                {
                    credential.ServiceUrl(SqsBroker.Url);
                    credential.AccessKeyId("test");
                    credential.SecretAccessKey("test");
                });
                c.MaxConcurrentMessages(2);
            });
        });
        await using var provider = services.BuildServiceProvider();
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();
        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);
            await Task.Delay(500);

            var publisher = provider.GetRequiredService<IPublisher>();
            for (var i = 0; i < 6; i++) await publisher.PublishAsync(new ThrottledJob { Id = Guid.NewGuid() });

            await Polling.WaitUntilAsync(() => ThrottledJobConsumer.Done == 6, TimeSpan.FromSeconds(60), pollMs: 200);
            ThrottledJobConsumer.Peak.ShouldBe(2);
        }
        finally
        {
            await cts.CancelAsync();
            try
            {
                await connector.StopAsync();
                await startTask;
            }
            catch
            {
            }
        }
    }
}
