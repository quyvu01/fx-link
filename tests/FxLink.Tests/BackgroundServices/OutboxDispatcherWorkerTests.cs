using System.Collections.Concurrent;
using System.Text.Json;
using FxLink.Abstractions;
using FxLink.BackgroundServices;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Implementations;
using FxLink.InMemory;
using FxLink.PipelineBehaviors;
using FxLink.Registries;
using FxLink.Registries.Implementations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FxLink.Tests.BackgroundServices;

public class OutboxDispatcherWorkerTests
{
    private sealed record Payload(string Value);

    private sealed class RecordingClientConnector<TMessage>(int expectedCount = 1) : IClientConnector<TMessage>
        where TMessage : class
    {
        private readonly TaskCompletionSource _completion = new();
        public List<TMessage> Received { get; } = [];

        public Task WhenReceived => _completion.Task;

        public Task SendAsync(TMessage message, IContext context, CancellationToken token = default)
        {
            lock (Received)
            {
                Received.Add(message);
                if (Received.Count >= expectedCount) _completion.TrySetResult();
            }

            return Task.CompletedTask;
        }
    }

    // A scoped store that remembers which instance marked each message dispatched: a backend such as an EF Core
    // DbContext is not safe to share between partitions that are dispatched at the same time.
    private sealed class ScopedStore(IOutboxStore inner, ConcurrentBag<Guid> usedBy) : IOutboxStore
    {
        private readonly Guid _instance = Guid.NewGuid();

        public Task EnqueueAsync(OutboxMessage message, CancellationToken token = default) =>
            inner.EnqueueAsync(message, token);

        public Task<IReadOnlyList<Guid>> GetPendingPartitionKeysAsync(int max, CancellationToken token = default) =>
            inner.GetPendingPartitionKeysAsync(max, token);

        public Task<IReadOnlyList<OutboxMessage>> GetPendingByPartitionAsync(Guid partitionKey, int max,
            CancellationToken token = default) => inner.GetPendingByPartitionAsync(partitionKey, max, token);

        public Task<bool> MarkDispatchedAsync(Guid outboxMessageId, long leaseVersion,
            CancellationToken token = default)
        {
            usedBy.Add(_instance);
            return inner.MarkDispatchedAsync(outboxMessageId, leaseVersion, token);
        }

        public Task<bool> MarkFailedAsync(Guid outboxMessageId, long leaseVersion, string error,
            CancellationToken token = default) => inner.MarkFailedAsync(outboxMessageId, leaseVersion, error, token);

        public Task<bool> MarkDeadLetteredAsync(Guid outboxMessageId, long leaseVersion, string reason,
            CancellationToken token = default) =>
            inner.MarkDeadLetteredAsync(outboxMessageId, leaseVersion, reason, token);

        public Task DeleteDispatchedBeforeAsync(DateTime cutoff, CancellationToken token = default) =>
            inner.DeleteDispatchedBeforeAsync(cutoff, token);
    }

    // A connector that fails (or hangs) while told to, and that can report the broker as unavailable.
    private sealed class FlakyConnector<TMessage> : IClientConnector<TMessage> where TMessage : class
    {
        private int _sent;
        public volatile bool Fail;
        public volatile bool Hang;
        public int Sent => Volatile.Read(ref _sent);

        public async Task SendAsync(TMessage message, IContext context, CancellationToken token = default)
        {
            if (Hang) await Task.Delay(Timeout.Infinite, token);
            if (Fail) throw new InvalidOperationException("The broker is unreachable");
            Interlocked.Increment(ref _sent);
        }
    }

    private sealed class SwitchableBroker : IMessageBrokerConnector, IBrokerAvailability
    {
        public volatile bool Available = true;
        public bool IsAvailable => Available;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ReadyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    // A broker that recognises the exception FlakyConnector throws as an outage.
    private sealed class ClassifyingBroker : IMessageBrokerConnector, IBrokerFailureClassifier
    {
        public bool IsBrokerUnavailable(Exception exception) => exception is InvalidOperationException;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ReadyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static (OutboxDispatcherWorker Worker, InMemoryOutboxStore Outbox, FlakyConnector<Payload> Connector)
        BuildFlaky(OutboxDispatcherOptions options, IMessageBrokerConnector broker = null)
    {
        var leaseStore = new InMemoryPartitionLeaseStore();
        var outboxStore = new InMemoryOutboxStore(leaseStore);
        var connector = new FlakyConnector<Payload>();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IOutboxStore>(outboxStore);
        services.AddSingleton<IPartitionLeaseStore>(leaseStore);
        services.AddSingleton<IClientConnector<Payload>>(connector);
        if (broker is not null) services.AddSingleton(broker);
        services.AddTransient(typeof(PublisherPipelineBehaviorOrchestrator<>));
        services.AddSingleton(typeof(OutboxTypedRowSender<>));
        services.AddSingleton<OutboxRowSender>();
        var provider = services.BuildServiceProvider();
        var registry = new OutboxRegistry();
        registry.RegisterDefault();

        var worker = new OutboxDispatcherWorker(registry, provider, provider.GetRequiredService<OutboxRowSender>(),
            provider.GetRequiredService<ILogger<OutboxDispatcherWorker>>(), options);
        return (worker, outboxStore, connector);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("Condition was not met in time.");
            await Task.Delay(20);
        }
    }

    private static async Task<int> PendingAsync(InMemoryOutboxStore outbox, IEnumerable<Guid> partitions)
    {
        var count = 0;
        foreach (var partition in partitions) count += (await outbox.GetPendingByPartitionAsync(partition, 100)).Count;
        return count;
    }

    private static OutboxDispatcherOptions FastOptions => new()
    {
        PollInterval = TimeSpan.FromMilliseconds(30),
        LeaseDuration = TimeSpan.FromSeconds(5),
        LeaseRenewInterval = TimeSpan.FromSeconds(2)
    };

    private static OutboxMessage RowFor(Payload payload, Guid partitionKey)
    {
        IHeaders headers = new HeaderBag();
        return new OutboxMessage
        {
            PartitionKey = partitionKey,
            MessageType = typeof(Payload).AssemblyQualifiedName,
            Payload = JsonSerializer.Serialize(payload, MessagingConstants.JsonSerializerOptions),
            SerializedHeaders = JsonSerializer.Serialize(headers, MessagingConstants.JsonSerializerOptions)
        };
    }

    private static (IServiceProvider Provider, InMemoryOutboxStore Outbox, RecordingClientConnector<Payload> Connector)
        BuildSystem(int expectedSendCount = 1)
    {
        var leaseStore = new InMemoryPartitionLeaseStore();
        var outboxStore = new InMemoryOutboxStore(leaseStore);
        var connector = new RecordingClientConnector<Payload>(expectedSendCount);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IOutboxStore>(outboxStore);
        services.AddSingleton<IPartitionLeaseStore>(leaseStore);
        services.AddSingleton<IClientConnector<Payload>>(connector);
        services.AddTransient(typeof(PublisherPipelineBehaviorOrchestrator<>));
        services.AddSingleton(typeof(OutboxTypedRowSender<>));
        services.AddSingleton<OutboxRowSender>();
        var provider = services.BuildServiceProvider();

        return (provider, outboxStore, connector);
    }

    [Fact]
    public async Task Dispatches_an_enqueued_message_and_marks_it_dispatched()
    {
        var (provider, outboxStore, connector) = BuildSystem();
        var registry = new OutboxRegistry();
        registry.RegisterDefault();

        var partitionKey = Guid.NewGuid();
        await outboxStore.EnqueueAsync(RowFor(new Payload("hello"), partitionKey));

        var worker = new OutboxDispatcherWorker(registry, provider, provider.GetRequiredService<OutboxRowSender>(),
            provider.GetRequiredService<ILogger<OutboxDispatcherWorker>>(), FastOptions);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await connector.WhenReceived.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        connector.Received.ShouldBe([new Payload("hello")]);
        (await outboxStore.GetPendingByPartitionAsync(partitionKey, 10)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Preserves_order_within_a_single_partition()
    {
        var (provider, outboxStore, connector) = BuildSystem(expectedSendCount: 2);
        var registry = new OutboxRegistry();
        registry.RegisterDefault();

        var partitionKey = Guid.NewGuid();
        await outboxStore.EnqueueAsync(RowFor(new Payload("first"), partitionKey));
        await outboxStore.EnqueueAsync(RowFor(new Payload("second"), partitionKey));

        var worker = new OutboxDispatcherWorker(registry, provider, provider.GetRequiredService<OutboxRowSender>(),
            provider.GetRequiredService<ILogger<OutboxDispatcherWorker>>(), FastOptions);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await connector.WhenReceived.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        connector.Received.ShouldBe([new Payload("first"), new Payload("second")]);
    }

    [Fact]
    public async Task Dispatches_independent_partitions_without_blocking_each_other()
    {
        var (provider, outboxStore, connector) = BuildSystem(expectedSendCount: 2);
        var registry = new OutboxRegistry();
        registry.RegisterDefault();

        await outboxStore.EnqueueAsync(RowFor(new Payload("partition-a"), Guid.NewGuid()));
        await outboxStore.EnqueueAsync(RowFor(new Payload("partition-b"), Guid.NewGuid()));

        var worker = new OutboxDispatcherWorker(registry, provider, provider.GetRequiredService<OutboxRowSender>(),
            provider.GetRequiredService<ILogger<OutboxDispatcherWorker>>(), FastOptions);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await connector.WhenReceived.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        connector.Received.Count.ShouldBe(2);
        connector.Received.ShouldContain(new Payload("partition-a"));
        connector.Received.ShouldContain(new Payload("partition-b"));
    }

    [Fact]
    public async Task Each_partition_is_dispatched_with_a_store_of_its_own_scope()
    {
        var leaseStore = new InMemoryPartitionLeaseStore();
        var shared = new InMemoryOutboxStore(leaseStore);
        var connector = new RecordingClientConnector<Payload>(expectedCount: 2);
        var usedBy = new ConcurrentBag<Guid>();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IOutboxStore>(_ => new ScopedStore(shared, usedBy));
        services.AddSingleton<IPartitionLeaseStore>(leaseStore);
        services.AddSingleton<IClientConnector<Payload>>(connector);
        services.AddTransient(typeof(PublisherPipelineBehaviorOrchestrator<>));
        services.AddSingleton(typeof(OutboxTypedRowSender<>));
        services.AddSingleton<OutboxRowSender>();
        var provider = services.BuildServiceProvider();
        var registry = new OutboxRegistry();
        registry.RegisterDefault();

        await shared.EnqueueAsync(RowFor(new Payload("partition-a"), Guid.NewGuid()));
        await shared.EnqueueAsync(RowFor(new Payload("partition-b"), Guid.NewGuid()));

        var worker = new OutboxDispatcherWorker(registry, provider, provider.GetRequiredService<OutboxRowSender>(),
            provider.GetRequiredService<ILogger<OutboxDispatcherWorker>>(), FastOptions);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await connector.WhenReceived.WaitAsync(TimeSpan.FromSeconds(3));
            await Task.Delay(200); // the second partition marks its row after sending it
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        usedBy.Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public async Task Sends_nothing_and_counts_no_attempt_while_the_broker_is_unavailable()
    {
        var broker = new SwitchableBroker { Available = false };
        var options = FastOptions;
        options.MaxAttemptsBeforeDeadLetter = 2;
        var (worker, outbox, connector) = BuildFlaky(options, broker);
        var partitions = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        foreach (var partition in partitions) await outbox.EnqueueAsync(RowFor(new Payload("waiting"), partition));

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(500); // many ticks, far more than MaxAttemptsBeforeDeadLetter
            connector.Sent.ShouldBe(0);
            (await PendingAsync(outbox, partitions)).ShouldBe(3);

            broker.Available = true;
            await WaitUntilAsync(() => connector.Sent == 3, TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        (await PendingAsync(outbox, partitions)).ShouldBe(0);
    }

    [Fact]
    public async Task Several_different_messages_failing_in_a_row_are_not_dead_lettered_and_are_sent_when_it_recovers()
    {
        // A connector that does not report its availability: the dispatcher can only tell from the failures.
        var options = FastOptions;
        options.MaxAttemptsBeforeDeadLetter = 2;
        var (worker, outbox, connector) = BuildFlaky(options);
        connector.Fail = true;
        var partitions = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList();
        foreach (var partition in partitions) await outbox.EnqueueAsync(RowFor(new Payload("outage"), partition));

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(500);
            (await PendingAsync(outbox, partitions)).ShouldBe(5); // none dead-lettered (a dead letter is not pending)

            connector.Fail = false;
            await WaitUntilAsync(() => connector.Sent == 5, TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_failure_the_broker_recognises_as_an_outage_is_never_dead_lettered_even_for_one_message()
    {
        var options = FastOptions;
        options.MaxAttemptsBeforeDeadLetter = 2;
        var (worker, outbox, connector) = BuildFlaky(options, new ClassifyingBroker());
        connector.Fail = true;
        var partition = Guid.NewGuid();
        await outbox.EnqueueAsync(RowFor(new Payload("alone"), partition));

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(500); // far more ticks than MaxAttemptsBeforeDeadLetter
            (await PendingAsync(outbox, [partition])).ShouldBe(1);

            connector.Fail = false;
            await WaitUntilAsync(() => connector.Sent == 1, TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task One_message_that_keeps_failing_is_still_dead_lettered()
    {
        var options = FastOptions;
        options.MaxAttemptsBeforeDeadLetter = 3;
        var (worker, outbox, connector) = BuildFlaky(options);
        connector.Fail = true;
        var partition = Guid.NewGuid();
        await outbox.EnqueueAsync(RowFor(new Payload("poison"), partition));

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => PendingAsync(outbox, [partition]).GetAwaiter().GetResult() == 0,
                TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        connector.Sent.ShouldBe(0);
    }

    [Fact]
    public async Task A_send_that_never_finishes_is_canceled_after_the_send_timeout_and_counted_as_a_failure()
    {
        var options = FastOptions;
        options.MaxAttemptsBeforeDeadLetter = 2;
        options.SendTimeout = TimeSpan.FromMilliseconds(100);
        var (worker, outbox, connector) = BuildFlaky(options);
        connector.Hang = true;
        var partition = Guid.NewGuid();
        await outbox.EnqueueAsync(RowFor(new Payload("hangs"), partition));

        await worker.StartAsync(CancellationToken.None);
        try
        {
            // Without a timeout the first send would never return and the message would stay pending for ever.
            await WaitUntilAsync(() => PendingAsync(outbox, [partition]).GetAwaiter().GetResult() == 0,
                TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }
}
