namespace PubSub.Contracts;

// The message every subscriber receives. A publisher and its subscribers share this contract, nothing else.
public sealed class OrderPlaced
{
    public Guid OrderId { get; set; }
    public string Customer { get; set; }
    public decimal Total { get; set; }
}
