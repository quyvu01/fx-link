using FxLink.Abstractions.RoutingSlip;

namespace FxLink.Implementations.RoutingSlip;

internal class ExecuteResult(ExecuteResultState executeResultState) : IExecuteResult
{
    public ExecuteResultState ExecuteResultState { get; } = executeResultState;
    public Exception Exception { get; private set; }
    internal void Fault(Exception exception = null) => Exception = exception;
}

internal sealed class ExecuteResult<TLog>(ExecuteResultState executeResultState, TLog log = null) :
    ExecuteResult(executeResultState), IExecuteResult<TLog> where TLog : class
{
    public TLog Log { get; } = log;
}

internal sealed record ExecuteResultWithLog(ExecuteResultState ExecuteResultState, object Log, Exception Exception);