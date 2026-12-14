using FxLink.Abstractions.StateMachine;
using FxLink.Contexts;

namespace FxLink.Entities;

internal sealed record StateMachineStateBag<TInstance>(
    IStateMachineContext<TInstance> Context,
    string CurrentState,
    string PreviousState) where TInstance : IStateMachineInstance;