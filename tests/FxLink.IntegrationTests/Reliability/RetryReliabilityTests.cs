using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.IntegrationTests.Support;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Reliability;

// What retry and the dead-letter queue promise, proven on real RabbitMQ: a consumer that fails is tried again after the
// waits it was given, and a message that cannot succeed ends in the dead-letter queue instead of being lost or looping.
[Trait("Broker", "RabbitMq")]
[Trait("Database", "Postgres")]
[Trait("Guarantee", "Retry")]
public class RetryReliabilityTests
{
    public sealed class Charge
    {
        public Guid ChargeId { get; set; }
        public string Behavior { get; set; }
    }

    public sealed class Attempts
    {
        public ConcurrentDictionary<Guid, int> PerCharge { get; } = new();
        public ConcurrentQueue<Guid> Succeeded { get; } = new();
    }

    public sealed class ChargeConsumer(Attempts attempts) : IConsumer<Charge>
    {
        public Task ConsumeAsync(IConsumeContext<Charge> context, CancellationToken token = default)
        {
            var charge = context.Message;
            var attempt = attempts.PerCharge.AddOrUpdate(charge.ChargeId, 1, (_, n) => n + 1);
            switch (charge.Behavior)
            {
                case "invalid":
                    throw new InvalidDataException("malformed");
                case "broken":
                    throw new InvalidOperationException("the gateway is down");
                case "flaky" when attempt <= 2:
                    throw new InvalidOperationException("the gateway timed out");
            }

            attempts.Succeeded.Enqueue(charge.ChargeId);
            return Task.CompletedTask;
        }
    }

    public sealed class ChargeConsumerDefinition : ConsumerDefinition<ChargeConsumer>
    {
        public override void Configure(IConsumerConfigurator<ChargeConsumer> options) =>
            options.UseMessageRetry(retry =>
            {
                retry.Intervals(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
                retry.Ignore<InvalidDataException>();
            });
    }

    private static Task<ReliabilityHost> StartAsync(Attempts attempts) => ReliabilityHost.StartAsync(
        (services, _) => services.AddSingleton(attempts),
        opts =>
        {
            opts.AddConsumer<ChargeConsumer>();
            opts.AddConsumerDefinition<ChargeConsumerDefinition>();
        });

    private static async Task<int> DeadLettersAsync(ReliabilityHost host)
    {
        var queue = (await host.QueueNamesAsync()).FirstOrDefault(n =>
            n.Contains(nameof(ChargeConsumer), StringComparison.OrdinalIgnoreCase) &&
            n.Contains("deadletter", StringComparison.OrdinalIgnoreCase));
        return queue is null ? 0 : await host.MessageCountAsync(queue);
    }

    private static async Task<Guid> PublishAsync(ReliabilityHost host, string behavior)
    {
        var charge = new Charge { ChargeId = Guid.NewGuid(), Behavior = behavior };
        await host.QueueOfAsync(typeof(ChargeConsumer)); // publishing before the queue exists would drop the message
        await host.Services.GetRequiredService<IPublisher>().PublishAsync(charge);
        return charge.ChargeId;
    }

    [Fact]
    public async Task A_consumer_that_fails_twice_succeeds_on_the_third_try_and_nothing_is_dead_lettered()
    {
        var attempts = new Attempts();
        await using var host = await StartAsync(attempts);

        var id = await PublishAsync(host, "flaky");

        await Polling.WaitUntilAsync(() => attempts.Succeeded.Contains(id), TimeSpan.FromSeconds(30));
        attempts.PerCharge[id].ShouldBe(3);
        attempts.Succeeded.Count(x => x == id).ShouldBe(1);
        (await DeadLettersAsync(host)).ShouldBe(0);
    }

    [Fact]
    public async Task A_message_that_keeps_failing_is_dead_lettered_once_the_waits_run_out()
    {
        var attempts = new Attempts();
        await using var host = await StartAsync(attempts);

        var id = await PublishAsync(host, "broken");

        await Polling.WaitUntilAsync(() => DeadLettersAsync(host).GetAwaiter().GetResult() >= 1,
            TimeSpan.FromSeconds(30), pollMs: 250);
        await Task.Delay(TimeSpan.FromSeconds(2)); // a message that kept looping would keep adding attempts
        attempts.PerCharge[id].ShouldBe(3); // the first try and one for each wait
        (await DeadLettersAsync(host)).ShouldBe(1);
        attempts.Succeeded.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_ignored_exception_is_dead_lettered_at_once_without_a_retry()
    {
        var attempts = new Attempts();
        await using var host = await StartAsync(attempts);

        var id = await PublishAsync(host, "invalid");

        await Polling.WaitUntilAsync(() => DeadLettersAsync(host).GetAwaiter().GetResult() >= 1,
            TimeSpan.FromSeconds(30), pollMs: 250);
        await Task.Delay(TimeSpan.FromSeconds(2));
        attempts.PerCharge[id].ShouldBe(1);
        (await DeadLettersAsync(host)).ShouldBe(1);
    }
}
