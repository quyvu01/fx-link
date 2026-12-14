using FxLink.Abstractions.StateMachine;
using FxLink.Contexts;

namespace StateMachine.StateMachines.Inventory;

public class InventoryReservationStateObserver(ILogger<InventoryReservationStateObserver> logger)
    : IStateObserver<InventoryReservationInstance>
{
    public Task StateChangeAsync(IStateMachineContext<InventoryReservationInstance> context, IState currentState,
        IState previousState,
        CancellationToken token = default)
    {
        logger.LogInformation("[StateObserver] InventoryReservation {OrderId}: {Previous} -> {Current}",
            context.Instance.CorrelationId, previousState?.Name, currentState.Name);
        return Task.CompletedTask;
    }
}