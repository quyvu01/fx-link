namespace RoutingSlip.Contracts;

// The arguments of each step and the log each one leaves behind. The log is what the step needs to undo itself:
// when a later step fails, FxLink hands it back to the same activity to compensate.

public sealed class ReserveStockArgs
{
    public Guid OrderId { get; set; }
    public string Sku { get; set; }
    public int Quantity { get; set; }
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

    // Lets the demo make the charge fail, to watch the stock being released.
    public bool Decline { get; set; }
}

public sealed class ChargeCardLog
{
    public Guid PaymentId { get; set; }
    public decimal Amount { get; set; }
}

// Added to the slip while it runs: a big charge asks for a review before the order is confirmed.
public sealed class ReviewPaymentArgs
{
    public Guid OrderId { get; set; }
    public decimal Amount { get; set; }
}

public sealed class ConfirmOrderArgs
{
    public Guid OrderId { get; set; }
}
