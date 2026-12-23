using FxLink.Abstractions.StateMachine;
using FxLink.Contexts;

namespace StateMachine.Reservations;

// Told about every transition of a reservation.
public sealed class ReservationStateObserver(ILogger<ReservationStateObserver> logger)
    : IStateObserver<ReservationInstance>
{
    public Task StateChangeAsync(IStateMachineContext<ReservationInstance> context, IState currentState,
        IState previousState, CancellationToken token = default)
    {
        logger.LogInformation("[Reservations] Order {OrderId}: {Previous} -> {Current}", context.Instance.CorrelationId,
            previousState?.Name ?? "Initial", currentState.Name);
        return Task.CompletedTask;
    }
}
