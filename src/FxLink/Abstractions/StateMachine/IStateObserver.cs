using FxLink.Contexts;

namespace FxLink.Abstractions.StateMachine;

public interface IStateObserver;

public interface IStateObserver<in TInstance> : IStateObserver where TInstance : IStateMachineInstance
{
    Task StateChangeAsync(IStateMachineContext<TInstance> context, IState currentState, IState previousState,
        CancellationToken token = default);
}