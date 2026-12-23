namespace RoutingSlip.Contracts;

// What the order asks the slip to demonstrate. It travels in the arguments of the steps that act on it, so each
// activity decides for itself what its scenario means.
public enum OrderScenario
{
    // Every step completes.
    Happy,

    // The payment step adds a review step to the itinerary while the slip is running.
    Revise,

    // The first step ends the slip without a fault: the steps after it never run and nothing is compensated.
    Terminate,

    // The payment step faults, so the steps that completed before it are compensated.
    Compensate,

    // A step is addressed by a queue name (a Uri) instead of its argument type, like a step of another system.
    Dynamic
}

// The arguments of each step and the log each one leaves behind. The log is what the step needs to undo itself:
// when a later step fails, FxLink hands it back to the same activity to compensate.

public sealed class ReserveStockArgs
{
    public Guid OrderId { get; set; }
    public string Sku { get; set; }
    public int Quantity { get; set; }
    public OrderScenario Scenario { get; set; }
}

public sealed class ReserveStockLog
{
    public Guid ReservationId { get; set; }
    public string Sku { get; set; }
    public int Quantity { get; set; }
}

public sealed class ChargeCardArgs
{
    public Guid OrderId { get; set; }
    public decimal Amount { get; set; }
    public OrderScenario Scenario { get; set; }
}

public sealed class ChargeCardLog
{
    public Guid PaymentId { get; set; }
    public decimal Amount { get; set; }
}

// Added to the slip while it runs, by the Revise scenario.
public sealed class ReviewPaymentArgs
{
    public Guid OrderId { get; set; }
    public decimal Amount { get; set; }
}

// Sent to a step by its queue name only: the sender never references this type.
public sealed class SendReceiptArgs
{
    public Guid OrderId { get; set; }
    public decimal Amount { get; set; }
}

public sealed class ConfirmOrderArgs
{
    public Guid OrderId { get; set; }
}
