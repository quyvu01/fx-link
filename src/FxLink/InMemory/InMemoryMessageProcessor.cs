using System.Collections.Concurrent;
using System.Threading.Channels;
using FxLink.Contexts;
using FxLink.Entities;

namespace FxLink.InMemory;

internal class InMemoryMessageProcessor<TMessage>
    : IInMemoryMessageProcessor<TMessage> where TMessage : class
{
    private readonly ConcurrentQueue<MessageData<TMessage>> _inboundMessages = [];
    private readonly ConcurrentQueue<MessageData<TMessage>> _processingMessages = [];
    // One release per queued message, so the count has to be able to climb: with a maximum of 1 a second message
    // queued before the first was taken threw SemaphoreFullException and was left in the queue with no signal.
    private readonly SemaphoreSlim _processingRing = new(0);
    private readonly SemaphoreSlim _inboundRing = new(0);
    private readonly Channel<MessageData<TMessage>> _channel = Channel.CreateUnbounded<MessageData<TMessage>>();
    private readonly InMemoryScheduleCanceller _dispatcher;

    private void PushToDelayChannel(MessageData<TMessage> item, TimeSpan delay) => _ = Task.Run(async () =>
    {
        var token = CancellationToken.None;
        if (item.Context is IPublishContext { ScheduleToken: { } scheduleToken })
            token = _dispatcher.AcquiredToken(scheduleToken, delay);

        await Task.Delay(delay, token);
        await _channel.Writer.WriteAsync(item, CancellationToken.None);
    });

    public InMemoryMessageProcessor(InMemoryScheduleCanceller dispatcher)
    {
        _dispatcher = dispatcher;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                await _inboundRing.WaitAsync();
                if (!_inboundMessages.TryDequeue(out var messageData)) continue;
                if (messageData.Context is IPublishContext { DelayTime: { } delay })
                {
                    PushToDelayChannel(messageData, delay);
                    continue;
                }

                _processingMessages.Enqueue(messageData);
                _processingRing.Release();
            }
        });
        _ = Task.Run(async () =>
        {
            await foreach (var messageData in _channel.Reader.ReadAllAsync(CancellationToken.None))
            {
                _processingMessages.Enqueue(messageData);
                _processingRing.Release();
            }
        });
    }

    public Task PushMessageAsync(TMessage message, IContext context, CancellationToken token = default)
    {
        _inboundMessages.Enqueue(new MessageData<TMessage>(message, context, token));
        _inboundRing.Release();
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<MessageData<TMessage>> MessagesProcessingAsync()
    {
        while (true)
        {
            await _processingRing.WaitAsync();
            if (_processingMessages.TryDequeue(out var messageData))
                yield return messageData;
        }
        // ReSharper disable once IteratorNeverReturns
    }
}