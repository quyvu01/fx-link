using FxLink.Abstractions.RoutingSlip;

namespace FxLink.Contexts;

public interface IExecuteContext<out TArgument> : IContext where TArgument : class
{
    TArgument Argument { get; }
    IExecuteResult Completed();
    IExecuteResult Fault(Exception exception = null);
    IExecuteResult Terminate();
    IExecuteResult ReviseItinerary(Action<IItineraryBuilder> builder);
}

public interface IExecuteContext<out TArgument, TLog> : IContext
    where TArgument : class where TLog : class
{
    TArgument Argument { get; }
    TLog Log { get; }
    IExecuteResult<TLog> Completed(TLog logs);
    IExecuteResult<TLog> Fault(Exception exception = null);
    IExecuteResult<TLog> Terminate();
    IExecuteResult<TLog> ReviseItinerary(TLog logs, Action<IItineraryBuilder> builder);
}