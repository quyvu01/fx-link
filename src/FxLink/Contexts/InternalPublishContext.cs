namespace FxLink.Contexts;

internal class InternalPublishContext<TMessage> : AbstractContext, IPublishContext<TMessage> where TMessage : class
{
    private InternalPublishContext(IPublishContext context) : base(context.Headers, context.CorrelationId,
        context.SentTime, context.HostInfo, context.MessageId)
    {
    }


    internal InternalPublishContext(IPublishContext context, TMessage message)
        : this(context)
    {
        DelayTime = context.DelayTime;
        TimeToLive = context.TimeToLive;
        ScheduleToken = context.ScheduleToken;
        RequesterId = context.RequesterId;
        Message = message;
    }

    public TimeSpan? DelayTime { get; }
    public TimeSpan? TimeToLive { get; }
    public Guid? ScheduleToken { get; }
    public Guid? RequesterId { get; }
    public TMessage Message { get; }
}