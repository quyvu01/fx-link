using FxLink.Abstractions.StateMachine;
using FxLink.Entities;
using FxLink.Implementations.StateMachines;
using Microsoft.Extensions.Logging;

namespace FxLink.StateMachines;

internal sealed class StateMachineObserver<TInstance>(
    IEnumerable<IStateObserver<TInstance>> stateObservers,
    ILogger<StateMachineObserver<TInstance>> logger = null)
    : IStateMachineObserver<TInstance> where TInstance : IStateMachineInstance
{
    public async Task StateChangedAsync(StateMachineStateBag<TInstance> context, CancellationToken token = default)
    {
        foreach (var stateObserver in stateObservers)
        {
            try
            {
                await stateObserver.StateChangeAsync(context.Context, State.Of(context.CurrentState),
                    State.Of(context.PreviousState), token);
            }
            catch (Exception e)
            {
                // The state is already committed: rethrowing would redeliver the message and run the event twice.
                logger?.LogError(e, "State observer {Observer} failed for instance {CorrelationId}",
                    stateObserver.GetType().Name, context.Context.Instance.CorrelationId);
            }
        }
    }
}
