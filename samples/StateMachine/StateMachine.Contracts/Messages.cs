namespace StateMachine.Contracts;

// Events that drive the reservation, all correlated by OrderId.
public sealed class ReserveStock
{
    public Guid OrderId { get; set; }
    public string Sku { get; set; }
    public int Quantity { get; set; }
}

public sealed class ConfirmReservation
{
    public Guid OrderId { get; set; }
}

public sealed class ReleaseStock
{
    public Guid OrderId { get; set; }
    public int Quantity { get; set; }
}

public sealed class GetReservation
{
    public Guid OrderId { get; set; }
}

public sealed class ReservationView
{
    public Guid OrderId { get; set; }
    public string State { get; set; }
    public string Sku { get; set; }
    public int Quantity { get; set; }
}

// The state machine asks the warehouse service, and waits for the answer or a timeout.
public sealed class CheckWarehouseStock
{
    public Guid OrderId { get; set; }
    public string Sku { get; set; }
}

public sealed class WarehouseStockChecked
{
    public Guid OrderId { get; set; }
    public bool InStock { get; set; }
}

// Published by the state machine when a reservation ends.
public sealed class StockReleased
{
    public Guid OrderId { get; set; }
}
