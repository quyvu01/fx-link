using FxLink.Abstractions.StateMachine;

namespace StateMachine.Reservations;

// The state of one reservation, one row per order. IVersion is the optimistic-concurrency token: two events racing
// on the same order cannot overwrite each other, the loser is retried.
public sealed class ReservationInstance : IStateMachineInstance, IVersion
{
    public Guid CorrelationId { get; set; }
    public string State { get; set; }
    public long Version { get; set; }

    public Guid OrderId { get; set; }
    public string Sku { get; set; }
    public int Quantity { get; set; }

    // Identifies the expiry message, so it can be cancelled.
    public Guid? ExpiryTokenId { get; set; }
}

// The message the expiry schedule sends back after its delay.
public sealed class ReservationExpired
{
    public Guid OrderId { get; set; }
}
