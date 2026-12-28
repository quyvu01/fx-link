using System.Diagnostics;
using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.Exceptions;
using FxLink.Telemetry;

namespace FxLink.Implementations;

internal class Requester<TRequest>(
    IClientConnector<TRequest> connector,
    IInMemoryResponseGetter inMemoryResponseGetter)
    : IInternalContext, IRequester<TRequest>
    where TRequest : class
{
    public Task<IResponseContext<TResponse>> RequestAsync<TResponse>(TRequest message,
        Action<IRequestContext> contextOptions, CancellationToken token = default) where TResponse : class
    {
        var context = Context is null ? RequestContext.New() : new RequestContext(Context);
        contextOptions?.Invoke(context);
        return RequestAsync<TResponse>(message, context, token);
    }

    public Task<IResponseContext<TResponse>> RequestAsync<TResponse>(TRequest message,
        CancellationToken token = default)
        where TResponse : class
        => RequestAsync<TResponse>(message, (Action<IRequestContext>)null, token);

    public IContext Context { get; private set; }
    public void SetContext(IContext context) => Context = context;

    private static readonly string Name = typeof(TRequest).DisplayName();

    // The span of a request lasts until the response arrives, and is the parent of the consume span of whoever handles it.
    private async Task<IResponseContext<TResponse>> RequestAsync<TResponse>(TRequest message, IRequestContext context,
        CancellationToken token = default) where TResponse : class
    {
        var activity = FxLinkTelemetry.Source.StartActivity($"{Name} request", ActivityKind.Client);
        if (activity is not null)
        {
            activity.SetTag(FxLinkTelemetry.Tags.MessagingOperationName, "request");
            activity.SetTag(FxLinkTelemetry.Tags.MessagingMessageId, context.MessageId.ToString("D"));
            activity.SetTag(FxLinkTelemetry.Tags.MessagingConversationId, context.CorrelationId.ToString("D"));
            activity.SetTag(FxLinkTelemetry.Tags.MessageType, typeof(TRequest).FullName);
        }

        TracePropagation.Inject(activity, context.Headers);
        using var scope = SendScope.Begin(activity, Name, "request");
        try
        {
            return await RequestCoreAsync<TResponse>(message, context, token);
        }
        catch (Exception ex)
        {
            activity.RecordException(ex);
            throw;
        }
        finally
        {
            activity?.Dispose();
        }
    }

    private async Task<IResponseContext<TResponse>> RequestCoreAsync<TResponse>(TRequest message,
        IRequestContext context, CancellationToken token) where TResponse : class
    {
        if (context.Timeout < TimeSpan.Zero)
            throw new FxLinkException.RequestTimeoutMustNotBeNegative(context.Timeout);
        using var tcs = CancellationTokenSource.CreateLinkedTokenSource(token);
        tcs.CancelAfter(context.Timeout);
        // Start waiting before sending: the reply can arrive before SendAsync returns (it waits for the
        // broker's publisher confirm), and one that finds nobody waiting is dropped.
        var responseTask = inMemoryResponseGetter.GetResponse<TResponse>(context.RequesterId, tcs.Token);
        try
        {
            await connector.SendAsync(message, context, tcs.Token);
        }
        catch
        {
            await tcs.CancelAsync();
            try
            {
                await responseTask;
            }
            catch
            {
                // Only the TimeoutException from the cancel above; the send failure is what the caller sees.
            }

            throw;
        }

        var (result, ctx, _) = await responseTask;
        if (!result.IsSuccess) throw result.Fault.ToException();
        var response = result.Data;
        return new ResponseContext<TResponse>(response, ctx, context.RequesterId);
    }
}