using FxLink.Entities;

namespace FxLink.Abstractions.StateMachine;

internal interface IStateMachineObserver<TInstance> where TInstance : IStateMachineInstance
{
    Task StateChangedAsync(StateMachineStateBag<TInstance> context, CancellationToken token = default);
}