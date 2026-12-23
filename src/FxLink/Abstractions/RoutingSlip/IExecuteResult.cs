using FxLink.Implementations.RoutingSlip;

namespace FxLink.Abstractions.RoutingSlip;

public interface IExecuteResult
{
    ExecuteResultState ExecuteResultState { get; }
    Exception Exception { get; }
    RevisedItinerary RevisedItinerary { get; }
}

public interface IExecuteResult<out TLog> : IExecuteResult where TLog : class
{
    TLog Log { get; }
}