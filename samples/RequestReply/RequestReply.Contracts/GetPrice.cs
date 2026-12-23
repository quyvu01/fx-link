namespace RequestReply.Contracts;

// The question one service asks another, and the answer it gets back.
public sealed class GetPrice
{
    public string Sku { get; set; }
}

public sealed class PriceQuote
{
    public string Sku { get; set; }
    public decimal Price { get; set; }
    public string Currency { get; set; }
}
