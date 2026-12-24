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
using FxLink.Supervision;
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

    // A connector that fails (or hangs) while told to: either as a message that is wrong, or as the broker being gone
    // (the BrokerUnavailableException every transport raises for that).
    private sealed class FlakyConnector<TMessage> : IClientConnector<TMessage> where TMessage : class
    {
        private int _sent;
        private int _attempts;
        public volatile bool Fail;
        public volatile bool FailAsOutage;
        public volatile bool Hang;
        public int Sent => Volatile.Read(ref _sent);
        public int Attempts => Volatile.Read(ref _attempts);

        public async Task SendAsync(TMessage message, IContext context, CancellationToken token = default)
        {
            Interlocked.Increment(ref _attempts);
            if (Hang) await Task.Delay(Timeout.Infinite, token);
            if (FailAsOutage)
                throw new BrokerUnavailableException("The broker is unreachable", new InvalidOperationException());
            if (Fail) throw new InvalidOperationException("The message cannot be sent");
            Interlocked.Increment(ref _sent);
        }
    }

    private static (OutboxDispatcherWorker Worker, InMemoryOutboxStore Outbox, FlakyConnector<Payload> Connector)
        BuildFlaky(OutboxDispatcherOptions options, IBrokerConnectionMonitor monitor = null)
    {
        var leaseStore = new InMemoryPartitionLeaseStore();
        var outboxStore = new InMemoryOutboxStore(leaseStore);
        var connector = new FlakyConnector<Payload>();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IOutboxStore>(outboxStore);
        services.AddSingleton<IPartitionLeaseStore>(leaseStore);
        services.AddSingleton<IClientConnector<Payload>>(connector);
        services.AddTransient(typeof(PublisherPipelineBehaviorOrchestrator<>));
        services.AddSingleton(typeof(OutboxTypedRowSender<>));
        services.AddSingleton<OutboxRowSender>();
        var provider = services.BuildServiceProvider();
        var registry = new OutboxRegistry();
        registry.RegisterDefault();

        var worker = new OutboxDispatcherWorker(registry, provider, provider.GetRequiredService<OutboxRowSender>(),
            provider.GetRequiredService<ILogger<OutboxDispatcherWorker>>(), options,
            monitor ?? new BrokerConnectionMonitor());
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
            provider.GetRequiredService<ILogger<OutboxDispatcherWorker>>(), FastOptions, new BrokerConnectionMonitor());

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
            provider.GetRequiredService<ILogger<OutboxDispatcherWorker>>(), FastOptions, new BrokerConnectionMonitor());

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
            provider.GetRequiredService<ILogger<OutboxDispatcherWorker>>(), FastOptions, new BrokerConnectionMonitor());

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
            provider.GetRequiredService<ILogger<OutboxDispatcherWorker>>(), FastOptions, new BrokerConnectionMonitor());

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
    public async Task While_the_broker_is_disconnected_one_partition_is_tried_per_tick_and_the_rest_wait_for_it()
    {
        var options = FastOptions;
        options.PollInterval = TimeSpan.FromMilliseconds(400);
        var monitor = new BrokerConnectionMonitor();
        monitor.ReportDisconnected(new InvalidOperationException("down"));
        var (worker, outbox, connector) = BuildFlaky(options, monitor);
        var partitions = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        foreach (var partition in partitions) await outbox.EnqueueAsync(RowFor(new Payload("waiting"), partition));

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => connector.Sent == 1, TimeSpan.FromSeconds(2));
            await Task.Delay(150); // still inside the first poll interval
            connector.Attempts.ShouldBe(1); // the probe, not every partition
            monitor.State.ShouldBe(BrokerConnectionState.Connected); // it went through: the broker is back

            await WaitUntilAsync(() => connector.Sent == 3, TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        (await PendingAsync(outbox, partitions)).ShouldBe(0);
    }

    [Fact]
    public async Task A_message_the_broker_cannot_take_is_never_dead_lettered_even_when_it_is_the_only_one()
    {
        var options = FastOptions;
        options.MaxAttemptsBeforeDeadLetter = 2;
        var (worker, outbox, connector) = BuildFlaky(options);
        connector.FailAsOutage = true;
        var partition = Guid.NewGuid();
        await outbox.EnqueueAsync(RowFor(new Payload("alone"), partition));

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(500); // far more ticks than MaxAttemptsBeforeDeadLetter
            (await PendingAsync(outbox, [partition])).ShouldBe(1);

            connector.FailAsOutage = false;
            await WaitUntilAsync(() => connector.Sent == 1, TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Several_messages_the_broker_cannot_take_wait_and_are_all_sent_when_it_is_back()
    {
        var options = FastOptions;
        options.MaxAttemptsBeforeDeadLetter = 2;
        var (worker, outbox, connector) = BuildFlaky(options);
        connector.FailAsOutage = true;
        var partitions = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList();
        foreach (var partition in partitions) await outbox.EnqueueAsync(RowFor(new Payload("outage"), partition));

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(500);
            (await PendingAsync(outbox, partitions)).ShouldBe(5); // none dead-lettered (a dead letter is not pending)

            connector.FailAsOutage = false;
            await WaitUntilAsync(() => connector.Sent == 5, TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task One_message_that_keeps_failing_for_its_own_reasons_is_still_dead_lettered()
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
    public async Task A_send_that_never_finishes_is_canceled_after_the_send_timeout_and_kept_as_an_outage()
    {
        var options = FastOptions;
        options.MaxAttemptsBeforeDeadLetter = 2;
        options.SendTimeout = TimeSpan.FromMilliseconds(100);
        var monitor = new BrokerConnectionMonitor();
        var (worker, outbox, connector) = BuildFlaky(options, monitor);
        connector.Hang = true;
        var partition = Guid.NewGuid();
        await outbox.EnqueueAsync(RowFor(new Payload("hangs"), partition));

        await worker.StartAsync(CancellationToken.None);
        try
        {
            // Without a timeout the first send would never return and the broker would never be found unreachable.
            await WaitUntilAsync(() => monitor.State == BrokerConnectionState.Disconnected, TimeSpan.FromSeconds(5));
            await Task.Delay(500); // far more attempts than MaxAttemptsBeforeDeadLetter
            (await PendingAsync(outbox, [partition])).ShouldBe(1);

            connector.Hang = false;
            await WaitUntilAsync(() => connector.Sent == 1, TimeSpan.FromSeconds(5));
            monitor.State.ShouldBe(BrokerConnectionState.Connected);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }
}
