using FxLink.Abstractions;
using FxLink.Contexts;
using RequestReply.Contracts;

namespace RequestReply.Pricing;

public sealed class GetPriceConsumer(ILogger<GetPriceConsumer> logger) : IConsumer<GetPrice>
{
    private static readonly Dictionary<string, decimal> Prices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["keyboard"] = 49.90m,
        ["monitor"] = 219.00m,
        ["mouse"] = 24.50m
    };

    public async Task ConsumeAsync(IConsumeContext<GetPrice> context, CancellationToken token = default)
    {
        var sku = context.Message.Sku;
        logger.LogInformation("[Pricing] Quote asked for {Sku}", sku);

        // ResponseAsync sends the answer back to the one caller that asked.
        await context.ResponseAsync(new PriceQuote
        {
            Sku = sku,
            Price = Prices.GetValueOrDefault(sku, 9.99m),
            Currency = "USD"
        }, token);
    }
}
