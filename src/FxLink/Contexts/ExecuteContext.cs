using FxLink.Abstractions.RoutingSlip;
using FxLink.Exceptions;
using FxLink.Implementations.RoutingSlip;

namespace FxLink.Contexts;

internal class ExecuteContext<TArgument> : AbstractContext, IExecuteContext<TArgument> where TArgument : class
{
    public ExecuteContext(TArgument argument, IHeaders headers, Guid correlationId)
        : base(headers, correlationId) => Argument = argument;

    public ExecuteContext(TArgument argument, IContext context) : base(context.Headers, context.CorrelationId)
        => Argument = argument;

    public IExecuteResult Fault(Exception exception = null)
    {
        var executionResult = new ExecuteResult(ExecuteResultState.Faulted);
        var finalException = exception ?? new RoutingSlipException.ExecuteFaultedWithoutException(typeof(TArgument));
        executionResult.Fault(finalException);
        return executionResult;
    }

    public IExecuteResult Terminate() => new ExecuteResult(ExecuteResultState.Terminated);

    public IExecuteResult ReviseItinerary(Action<IItineraryBuilder> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var itineraryBuilder = new ItineraryBuilder();
        builder.Invoke(itineraryBuilder);
        var revisedItinerary = new RevisedItinerary(itineraryBuilder.ItinerarySteps, itineraryBuilder.Variables);
        return new ExecuteResult(ExecuteResultState.Revised) { RevisedItinerary = revisedItinerary };
    }

    public TArgument Argument { get; }

    public IExecuteResult Completed() => new ExecuteResult(ExecuteResultState.Completed);
}

internal sealed class ExecuteContext<TArgument, TLog> : AbstractContext, IExecuteContext<TArgument, TLog>
    where TArgument : class where TLog : class
{
    public ExecuteContext(TArgument argument, IHeaders headers, Guid correlationId)
        : base(headers, correlationId) => Argument = argument;

    public ExecuteContext(TArgument argument, IContext context) : base(context.Headers, context.CorrelationId)
        => Argument = argument;

    public IExecuteResult<TLog> Fault(Exception exception = null)
    {
        var executionResult = new ExecuteResult<TLog>(ExecuteResultState.Faulted);
        var finalException = exception ?? new RoutingSlipException.ExecuteFaultedWithoutException(typeof(TArgument));
        executionResult.Fault(finalException);
        return executionResult;
    }

    public IExecuteResult<TLog> Terminate() => new ExecuteResult<TLog>(ExecuteResultState.Terminated);

    public IExecuteResult<TLog> ReviseItinerary(TLog logs, Action<IItineraryBuilder> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var itineraryBuilder = new ItineraryBuilder();
        builder.Invoke(itineraryBuilder);
        var revisedItinerary = new RevisedItinerary(itineraryBuilder.ItinerarySteps, itineraryBuilder.Variables);
        return new ExecuteResult<TLog>(ExecuteResultState.Revised, logs) { RevisedItinerary = revisedItinerary };
    }

    public TArgument Argument { get; }
    public TLog Log { get; private set; }

    public IExecuteResult<TLog> Completed(TLog logs) => new ExecuteResult<TLog>(ExecuteResultState.Completed, logs);
}