using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.Tests.EndToEnd;

public class InMemoryBurstTests
{
    public sealed class Ping
    {
        public int Number { get; set; }
    }

    private sealed class Collected
    {
        public ConcurrentBag<int> Numbers { get; } = [];
    }

    private sealed class PingConsumer(Collected collected) : IConsumer<Ping>
    {
        public Task ConsumeAsync(IConsumeContext<Ping> context, CancellationToken token = default)
        {
            collected.Numbers.Add(context.Message.Number);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Messages_published_in_a_burst_are_all_delivered()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Collected>();
        services.AddFxLink(cfg =>
        {
            cfg.UseInMemory();
            cfg.AddConsumer<PingConsumer>();
        });
        await using var provider = services.BuildServiceProvider();
        var publisher = provider.GetRequiredService<IPublisher>();
        var collected = provider.GetRequiredService<Collected>();
        const int count = 500;

        await Task.WhenAll(Enumerable.Range(0, count).Select(i => Task.Run(() =>
            publisher.PublishAsync(new Ping { Number = i }))));

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (collected.Numbers.Count < count && DateTime.UtcNow < deadline) await Task.Delay(20);

        collected.Numbers.OrderBy(n => n).ShouldBe(Enumerable.Range(0, count));
    }
}
