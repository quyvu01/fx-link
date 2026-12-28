using Samples.Telemetry;
using FxLink.Abstractions;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using RequestReply.Contracts;

var builder = WebApplication.CreateBuilder(args);
builder.AddSampleTelemetry("RequestReply.Catalog");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new() { Title = "RequestReply.Catalog", Version = "v1" }));

builder.Services.AddFxLink(opts => opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink")));

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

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
