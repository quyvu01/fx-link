using FxLink.Abstractions.StateMachine;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Implementations.StateMachines;

namespace FxLink.StateMachines;

internal abstract class StateMachineObserver
{
    internal abstract Task StateChangedInternalAsync<TMessage>(IConsumeContext<TMessage> context,
        CancellationToken token = default) where TMessage : class;
}

internal sealed class StateMachineObserver<TInstance>(IEnumerable<IStateObserver<TInstance>> stateObservers)
    : StateMachineObserver, IStateMachineObserver<TInstance> where TInstance : IStateMachineInstance
{
    public async Task StateChangedAsync(StateMachineStateBag<TInstance> context, CancellationToken token = default)
    {
        foreach (var stateObserver in stateObservers)
            await stateObserver.StateChangeAsync(context.Context, State.Of(context.CurrentState),
                State.Of(context.PreviousState), token);
    }

    internal override Task StateChangedInternalAsync<TMessage>(IConsumeContext<TMessage> context,
        CancellationToken token = default)
    {
        var stateBag = context.GetPayload<StateMachineStateBag<TInstance>>();
        return stateBag is null ? Task.CompletedTask : StateChangedAsync(stateBag, token);
    }
}