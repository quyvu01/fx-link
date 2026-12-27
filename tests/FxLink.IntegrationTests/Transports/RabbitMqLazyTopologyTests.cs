using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Extensions;
using FxLink.IntegrationTests.Support;
using FxLink.RabbitMq.Extensions;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Transports;

// A consumer declares the exchange and the queue of its messages when it starts. What a retry, a dead letter and a delayed
// message need is declared by the first one of them, so a message that never needs them costs the broker nothing for them.
// Own throwaway vhost per test. Durable(true) because RabbitMQ 4.x refuses the non-durable, non-exclusive queues FxLink
// declares by default.
[Trait("Broker", "RabbitMq")]
public class RabbitMqLazyTopologyTests
{
    public sealed class Plain { public Guid Id { get; init; } }
    public sealed class Flaky { public Guid Id { get; init; } }
    public sealed class Poison { public Guid Id { get; init; } }
    public sealed class Later { public Guid Id { get; init; } }

    public sealed class PlainConsumer : IConsumer<Plain>
    {
        public static readonly ConcurrentBag<Guid> Received = [];

        public Task ConsumeAsync(IConsumeContext<Plain> context, CancellationToken token = default)
        {
            Received.Add(context.Message.Id);
            return Task.CompletedTask;
        }
    }

    public sealed class FlakyConsumer : IConsumer<Flaky>
    {
        public static readonly ConcurrentDictionary<Guid, int> Attempts = new();

        public Task ConsumeAsync(IConsumeContext<Flaky> context, CancellationToken token = default)
        {
            if (Attempts.AddOrUpdate(context.Message.Id, 1, (_, n) => n + 1) == 1)
                throw new InvalidOperationException("first delivery fails");
            return Task.CompletedTask;
        }
    }

    public sealed class FlakyConsumerDefinition : ConsumerDefinition<FlakyConsumer>
    {
        public override void Configure(IConsumerConfigurator<FlakyConsumer> options) =>
            options.UseMessageRetry(retry => retry.Intervals(TimeSpan.FromMilliseconds(300)));
    }

    public sealed class PoisonConsumer : IConsumer<Poison>
    {
        public Task ConsumeAsync(IConsumeContext<Poison> context, CancellationToken token = default) =>
            throw new InvalidDataException("cannot be handled");
    }

    public sealed class PoisonConsumerDefinition : ConsumerDefinition<PoisonConsumer>
    {
        public override void Configure(IConsumerConfigurator<PoisonConsumer> options) =>
            options.UseMessageRetry(retry => retry.Ignore<InvalidDataException>());
    }

    public sealed class LaterConsumer : IConsumer<Later>
    {
        public static readonly ConcurrentDictionary<Guid, int> Received = new();

        public Task ConsumeAsync(IConsumeContext<Later> context, CancellationToken token = default)
        {
            Received.AddOrUpdate(context.Message.Id, 1, (_, n) => n + 1);
            return Task.CompletedTask;
        }
    }

    private sealed class Broker(HttpClient http, string vhost)
    {
        public async Task<HashSet<string>> ExchangesAsync() => await NamesAsync("exchanges");
        public async Task<HashSet<string>> QueuesAsync() => await NamesAsync("queues");

        public async Task<int> MessagesAsync(string queue)
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync(
                $"/api/queues/{Uri.EscapeDataString(vhost)}/{Uri.EscapeDataString(queue)}"));
            return doc.RootElement.TryGetProperty("messages", out var count) ? count.GetInt32() : 0;
        }

        public async Task<IReadOnlyList<(string Destination, string DestinationType)>> BindingsFromAsync(string exchange)
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync(
                $"/api/exchanges/{Uri.EscapeDataString(vhost)}/{Uri.EscapeDataString(exchange)}/bindings/source"));
            return doc.RootElement.EnumerateArray()
                .Select(b => (b.GetProperty("destination").GetString()!, b.GetProperty("destination_type").GetString()!))
                .ToList();
        }

        private async Task<HashSet<string>> NamesAsync(string kind)
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync($"/api/{kind}/{Uri.EscapeDataString(vhost)}"));
            return doc.RootElement.EnumerateArray().Select(e => e.GetProperty("name").GetString()!).ToHashSet();
        }
    }

    private static async Task RunAsync(bool delayScheduler, Func<Broker, IPublisher, Task> body)
    {
        await RabbitMqBroker.EnsureAsync();

        var vhost = $"fxlink-lazy-{Guid.NewGuid():N}";
        var escaped = Uri.EscapeDataString(vhost);
        using var http = new HttpClient { BaseAddress = new Uri(RabbitMqBroker.ManagementUrl) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            RabbitMqBroker.ManagementAuthorization);
        (await http.PutAsync($"/api/vhosts/{escaped}", new StringContent("{}", Encoding.UTF8, "application/json")))
            .EnsureSuccessStatusCode();
        (await http.PutAsync($"/api/permissions/{escaped}/guest",
                new StringContent("""{"configure":".*","write":".*","read":".*"}""", Encoding.UTF8,
                    "application/json")))
            .EnsureSuccessStatusCode();

        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddFxLink(o =>
            {
                o.AddConsumer<PlainConsumer>();
                o.AddConsumer<FlakyConsumer>();
                o.AddConsumerDefinition<FlakyConsumerDefinition>();
                o.AddConsumer<PoisonConsumer>();
                o.AddConsumerDefinition<PoisonConsumerDefinition>();
                o.AddConsumer<LaterConsumer>();
                o.AddRabbitMq(c =>
                {
                    c.Host(RabbitMqBroker.Host, vhost, RabbitMqBroker.AmqpPort);
                    c.Durable(true);
                });
                if (delayScheduler) o.UseRabbitMqDelayScheduler();
            });
            await using var provider = services.BuildServiceProvider();
            var connector = provider.GetRequiredService<IMessageBrokerConnector>();
            var broker = new Broker(http, vhost);

            using var cts = new CancellationTokenSource();
            var startTask = connector.StartAsync(cts.Token);
            try
            {
                await connector.WaitUntilReadyAsync(startTask);
                // Publishing before the queues are bound would drop the message as unroutable.
                await Polling.WaitUntilAsync(() => broker.QueuesAsync().GetAwaiter().GetResult()
                    .Count(q => q.Contains("Consumer", StringComparison.OrdinalIgnoreCase)) >= 4,
                    TimeSpan.FromSeconds(20), pollMs: 200);
                await body(broker, provider.GetRequiredService<IPublisher>());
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
        finally
        {
            await http.DeleteAsync($"/api/vhosts/{escaped}");
        }
    }

    private static string Exchange<TMessage>() => typeof(TMessage).GetExchangeName();

    private static class RabbitMqName
    {
        public static string RetryOf(string exchange) => exchange.GetRetryExchangeName();
        public static string DeadLetterOf(string exchange) => exchange.GetDeadLetterExchangeName();
        public static string DelayOf(string exchange) => exchange.GetDelayExchangeName();
        public static IEnumerable<string> ForRetry(IEnumerable<string> names) => names.Where(n => n.EndsWith(".retry"));
        public static IEnumerable<string> ForDeadLetter(IEnumerable<string> names) => names.Where(n => n.EndsWith(".deadletter"));
        public static IEnumerable<string> ForDelay(IEnumerable<string> names) => names.Where(n => n.EndsWith(".delay"));
    }

    private static bool AnyNamed(IEnumerable<string> names, params string[] parts) =>
        names.Any(n => parts.All(p => n.Contains(p, StringComparison.OrdinalIgnoreCase)));

    [Fact]
    public Task A_consumer_that_starts_declares_the_exchange_and_the_queue_of_its_messages_and_nothing_for_retries_dead_letters_or_delays() =>
        RunAsync(true, async (broker, _) =>
        {
            var exchanges = await broker.ExchangesAsync();
            var queues = await broker.QueuesAsync();

            exchanges.ShouldContain(Exchange<Plain>());
            exchanges.ShouldContain(Exchange<Poison>());
            AnyNamed(queues, nameof(PlainConsumer)).ShouldBeTrue();

            RabbitMqName.ForRetry(exchanges).ShouldBeEmpty();
            RabbitMqName.ForDeadLetter(exchanges).ShouldBeEmpty();
            RabbitMqName.ForDelay(exchanges).ShouldBeEmpty();
            AnyNamed(queues, "deadletter").ShouldBeFalse();
            AnyNamed(queues, "retry").ShouldBeFalse();
        });

    [Fact]
    public Task The_first_retry_declares_what_it_needs_and_nothing_else() =>
        RunAsync(true, async (broker, publisher) =>
        {
            var id = Guid.NewGuid();
            await publisher.PublishAsync(new Flaky { Id = id });

            await Polling.WaitUntilAsync(() => FlakyConsumer.Attempts.TryGetValue(id, out var n) && n >= 2,
                TimeSpan.FromSeconds(30), pollMs: 200);

            var exchanges = await broker.ExchangesAsync();
            exchanges.ShouldContain(RabbitMqName.RetryOf(Exchange<Flaky>()));
            RabbitMqName.ForRetry(exchanges).Count().ShouldBe(1); // not the other messages' retry exchanges
            RabbitMqName.ForDeadLetter(exchanges).ShouldBeEmpty();
            RabbitMqName.ForDelay(exchanges).ShouldBeEmpty();
            AnyNamed(await broker.QueuesAsync(), "deadletter").ShouldBeFalse();
        });

    [Fact]
    public Task The_first_dead_letter_declares_the_dead_letter_queue_and_the_message_is_in_it() =>
        RunAsync(true, async (broker, publisher) =>
        {
            await publisher.PublishAsync(new Poison { Id = Guid.NewGuid() });

            await Polling.WaitUntilAsync(() =>
            {
                var queue = broker.QueuesAsync().GetAwaiter().GetResult()
                    .FirstOrDefault(q => AnyNamed([q], nameof(PoisonConsumer), "deadletter"));
                return queue is not null && broker.MessagesAsync(queue).GetAwaiter().GetResult() == 1;
            }, TimeSpan.FromSeconds(30), pollMs: 250);

            var exchanges = await broker.ExchangesAsync();
            exchanges.ShouldContain(RabbitMqName.DeadLetterOf(Exchange<Poison>()));
            RabbitMqName.ForDeadLetter(exchanges).Count().ShouldBe(1);
            RabbitMqName.ForRetry(exchanges).ShouldBeEmpty(); // an exception that is ignored is not retried
        });

    [Fact]
    public Task Delayed_messages_published_at_once_declare_the_delay_exchange_once_and_each_arrives_once() =>
        RunAsync(true, async (broker, publisher) =>
        {
            (await broker.ExchangesAsync()).ShouldNotContain(RabbitMqName.DelayOf(Exchange<Later>()));

            var ids = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToList();
            await Task.WhenAll(ids.Select(id => publisher.PublishAsync(new Later { Id = id },
                c =>
                {
                    c.Headers.Set(MessagingConstants.Headers.DeliveryKindKey, MessagingConstants.DeliveryKinds.Delay);
                    c.DelayTime = TimeSpan.FromMilliseconds(500);
                })));

            await Polling.WaitUntilAsync(() => ids.All(LaterConsumer.Received.ContainsKey), TimeSpan.FromSeconds(30),
                pollMs: 200);
            await Task.Delay(TimeSpan.FromSeconds(2)); // a second copy would have arrived by now
            ids.ForEach(id => LaterConsumer.Received[id].ShouldBe(1));

            // Declared by the publisher, bound to the exchange of the message and not to the queue of a consumer.
            var delay = RabbitMqName.DelayOf(Exchange<Later>());
            (await broker.ExchangesAsync()).ShouldContain(delay);
            var bindings = await broker.BindingsFromAsync(delay);
            bindings.ShouldBe([(Exchange<Later>(), "exchange")]);
        });
}
