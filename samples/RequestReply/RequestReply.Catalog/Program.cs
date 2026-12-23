using FxLink.Abstractions;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using RequestReply.Contracts;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddFxLink(opts => opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "/")));

var app = builder.Build();

// Asks the pricing service and waits for its answer. IRequester<TRequest> is resolved by the request type.
app.MapGet("/prices/{sku}", async (string sku, IRequester<GetPrice> requester, CancellationToken token) =>
{
    try
    {
        var response = await requester.RequestAsync<PriceQuote>(new GetPrice { Sku = sku },
            // The request is abandoned on this side when nothing answers in time.
            request => request.Timeout = TimeSpan.FromSeconds(5), token);
        return Results.Ok(response.Message);
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
    }
});

app.Run();
