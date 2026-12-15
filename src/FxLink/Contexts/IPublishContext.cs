namespace FxLink.Contexts;

public interface IPublishContext : IContext
{
    TimeSpan? DelayTime { get; set; }
    TimeSpan? TimeToLive { get; set; }
    Guid? ScheduleToken { get; set; }
    Guid? RequesterId { get; set; }
}

public interface IPublishContext<out TMessage> : IContext where TMessage : class
{
    TimeSpan? DelayTime { get; }
    TimeSpan? TimeToLive { get; }
    Guid? ScheduleToken { get; }
    Guid? RequesterId { get; }
    TMessage Message { get; }
}