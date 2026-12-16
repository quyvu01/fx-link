using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.IntegrationTests.Fixtures;
using FxLink.IntegrationTests.Support;
using FxLink.Nats.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// Against the real local NATS (JetStream) container, with a stream of its own per run. A Uri-addressed routing slip step goes to an exchange of its own destination, so only the activity
// registered under that Uri receives it.
public class NatsRoutingSlipDestinationTests
{
    public sealed class AlphaArgs
    {
        public string Name { get; set; }
    }

    public sealed class BetaArgs
    {
        public string Name { get; set; }
    }

    public sealed class AlphaActivity : IExecuteActivity<AlphaArgs>
    {
        public static readonly ConcurrentBag<string> Received = [];

        public Task<IExecuteResult> ExecuteAsync(IExecuteContext<AlphaArgs> context, CancellationToken token = default)
        {
            Received.Add(context.Argument.Name);
            return Task.FromResult(context.Completed());
        }
    }

    public sealed class BetaActivity : IExecuteActivity<BetaArgs>
    {
        public static readonly ConcurrentBag<string> Received = [];

        public Task<IExecuteResult> ExecuteAsync(IExecuteContext<BetaArgs> context, CancellationToken token = default)
        {
            Received.Add(context.Argument.Name);
            return Task.FromResult(context.Completed());
        }
    }

    private static ServiceProvider BuildProvider(string streamName)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(opts =>
        {
            opts.AddNats(c =>
            {
                c.Server("nats://localhost:4222");
                c.StreamName(streamName);
                c.SubjectPrefix(streamName.ToLowerInvariant());
            });
            opts.AddRoutingSlip(cfg => cfg
                .AddActivity<AlphaActivity>(new Uri("queue:nats-destination-alpha"))
                .AddActivity<BetaActivity>(new Uri("queue:nats-destination-beta")));
        });
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Each_addressed_step_reaches_only_the_activity_registered_for_its_uri()
    {
        if (!await LocalBrokers.IsReachableAsync("localhost", 4222))
            return; // No local NATS container reachable — skipped, not failed.

        await using var provider = BuildProvider($"FxLinkDest{Guid.NewGuid():N}");
        var connector = provider.GetRequiredService<IMessageBrokerConnector>();
        var executor = provider.GetRequiredService<IRoutingSlipExecutor>();
        var tag = Guid.NewGuid().ToString("N");

        using var cts = new CancellationTokenSource();
        var startTask = connector.StartAsync(cts.Token);
        try
        {
            await connector.WaitUntilReadyAsync(startTask);

            await executor.RunAsync(cfg =>
            {
                cfg.AddTrackingNumber(Guid.NewGuid());
                cfg.AddArgument(new Uri("queue:nats-destination-alpha"), new { Name = $"alpha-{tag}" });
            });
            await executor.RunAsync(cfg =>
            {
                cfg.AddTrackingNumber(Guid.NewGuid());
                cfg.AddArgument(new Uri("queue:nats-destination-beta"), new { Name = $"beta-{tag}" });
            });

            await Polling.WaitUntilAsync(() =>
                AlphaActivity.Received.Contains($"alpha-{tag}") && BetaActivity.Received.Contains($"beta-{tag}"));
            await Task.Delay(500); // a wrongly delivered copy would have arrived by now

            AlphaActivity.Received.Count(n => n.EndsWith(tag)).ShouldBe(1);
            BetaActivity.Received.Count(n => n.EndsWith(tag)).ShouldBe(1);
            AlphaActivity.Received.ShouldNotContain($"beta-{tag}");
            BetaActivity.Received.ShouldNotContain($"alpha-{tag}");
        }
        finally
        {
            await cts.CancelAsync();
            try { await startTask; } catch (OperationCanceledException) { }
        }
    }
}
