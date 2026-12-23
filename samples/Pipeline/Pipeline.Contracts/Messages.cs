namespace Pipeline.Contracts;

public sealed class ChargePayment
{
    public Guid PaymentId { get; set; }
    public decimal Amount { get; set; }

    // "ok" succeeds, "flaky" fails twice then succeeds, "invalid" fails with a bad-data error, "broken" always fails.
    public string Behavior { get; set; }
}

// An interface contract: the producer publishes an anonymous object, the worker consumes the interface.
public interface IStockCounted
{
    string Sku { get; }
    int Quantity { get; }
}
