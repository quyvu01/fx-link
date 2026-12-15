using FxLink.Implementations.JobService.Messages;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Exceptions;
using FxLink.Serialization;
using FxLink.Statics;

namespace FxLink.Implementations.JobService;

internal sealed class JobConsumeContext<TJob>(
    IStartJob startJob,
    TJob job,
    IPublisher publisher,
    CancellationToken cancellationToken) : IJobConsumeContext<TJob> where TJob : class
{
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private readonly ConcurrentDictionary<Type, object> _payloads = [];
    private long _progressSequence;

    public Guid JobId => startJob.JobId;
    public Guid AttemptId => startJob.AttemptId;
    public int RetryAttempt => startJob.RetryAttempt;
    public long? LastProgressValue => startJob.LastProgressValue;
    public long? LastProgressLimit => startJob.LastProgressLimit;
    public TimeSpan ElapsedTime => _stopwatch.Elapsed;
    public CancellationToken CancellationToken => cancellationToken;
    public TJob Job => job;

    public Guid MessageId { get; } = Id.New();
    public Guid CorrelationId => startJob.JobId;
    public IHeaders Headers { get; } = new HeaderBag();
    public DateTime? SentTime { get; } = DateTime.UtcNow;
    public IHostInfo HostInfo => FxLink.Contexts.HostInfo.Current;

    public Task SetJobProgressAsync(long value, long? limit) =>
        publisher.PublishAsync(MessageContractActivator.CreateFrom<ISetJobProgress>(new
        {
            JobId,
            AttemptId,
            SequenceNumber = Interlocked.Increment(ref _progressSequence),
            Value = value,
            Limit = limit
        }), CancellationToken.None);

    public Task SaveJobStateAsync<TState>(TState state) where TState : class =>
        publisher.PublishAsync(MessageContractActivator.CreateFrom<ISaveJobState>(new
        {
            JobId,
            AttemptId,
            JobState = state is null
                ? null
                : JsonSerializer.Serialize(state, MessagingConstants.JsonSerializerOptions)
        }), CancellationToken.None);

    public bool TryGetJobState<TState>(out TState state) where TState : class
    {
        state = string.IsNullOrEmpty(startJob.JobState)
            ? null
            : JsonSerializer.Deserialize<TState>(startJob.JobState, MessagingConstants.JsonSerializerOptions);
        return state is not null;
    }

    public Task PublishAsync<TMessage>(TMessage message, Action<IPublishContext> contextOptions,
        CancellationToken token = default) where TMessage : class =>
        publisher.PublishAsync(message, contextOptions, token);

    public Task PublishAsync<TMessage>(TMessage message, CancellationToken token = default) where TMessage : class =>
        publisher.PublishAsync(message, token);

    public T GetPayload<T>() => _payloads.TryGetValue(typeof(T), out var payload)
        ? (T)payload
        : throw new FxLinkException.ContextPayloadNotFound(typeof(T));

    public bool TryGetPayload<T>(out T payload)
    {
        payload = default;
        if (!_payloads.TryGetValue(typeof(T), out var contextPayload))
        {
            return false;
        }

        payload = (T)contextPayload;
        return true;
    }


    public void SetPayload<T>(T payload) => _payloads[typeof(T)] = payload;
}