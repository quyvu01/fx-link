using FxLink.Abstractions.StateMachine;
using FxLink.Contexts;

namespace StateMachine.Reservations;

// A step that lives in its own class instead of a lambda: it gets dependencies from the container and can be
// reused. It moves the instance to Confirmed by name.
public sealed class ConfirmationActivity(ILogger<ConfirmationActivity> logger)
    : IStateMachineActivity<ReservationInstance>
{
    public Task ExecuteAsync(IStateMachineActivityContext<ReservationInstance> context,
        CancellationToken token = default)
    {
        logger.LogInformation("[Reservations] Order {OrderId}: {Quantity} x {Sku} confirmed", context.Instance.OrderId,
            context.Instance.Quantity, context.Instance.Sku);
        context.TranslationTo(nameof(ReservationStateMachine.Confirmed));
        return Task.CompletedTask;
    }

    public Task FaultedAsync(IStateMachineActivityContext<ReservationInstance> context, Exception exception,
        CancellationToken token = default)
    {
        logger.LogWarning(exception, "[Reservations] Order {OrderId}: confirming failed", context.Instance.OrderId);
        return Task.CompletedTask;
    }
}
