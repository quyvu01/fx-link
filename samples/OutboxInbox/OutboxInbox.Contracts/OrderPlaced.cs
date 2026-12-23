namespace OutboxInbox.Contracts;

public sealed class OrderPlaced
{
    public Guid OrderId { get; set; }
    public string Customer { get; set; }
    public decimal Total { get; set; }
}
