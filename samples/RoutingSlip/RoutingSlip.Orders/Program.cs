using Samples.Telemetry;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using RoutingSlip.Contracts;
using RoutingSlip.Orders;

var builder = WebApplication.CreateBuilder(args);
builder.AddSampleTelemetry("RoutingSlip.Orders");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new() { Title = "RoutingSlip.Orders", Version = "v1" }));

builder.Services.AddFxLink(opts =>
{
    // The events of the slips this service starts (see RoutingSlipEventsConsumer), and the last step of the slip.
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddRoutingSlip(slip => slip
        .AddActivity<ConfirmOrderActivity>()
        .AddActivity<SendReceiptActivity>(new Uri("queue:send-receipt"))); // reachable by its queue name
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink"));
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

app.MapPost("/orders", async (string sku, int quantity, decimal amount, OrderScenario? scenario, IRoutingSlipExecutor executor,
    CancellationToken token) =>
{
    var orderId = Guid.NewGuid();
    var trackingNumber = Guid.NewGuid();
    var kind = scenario ?? OrderScenario.Happy;

    // The itinerary: three services, one step each, run in order. If one fails the earlier ones are compensated.
    await executor.RunAsync(slip =>
    {
        slip.AddTrackingNumber(trackingNumber);
        slip.AddSubscription(); // tells RoutingSlipEventsConsumer what happens to the slip
        slip.AddActivity(new ReserveStockArgs { OrderId = orderId, Sku = sku, Quantity = quantity, Scenario = kind });
        slip.AddActivity(new ChargeCardArgs { OrderId = orderId, Amount = amount, Scenario = kind });

        // A step addressed by name: the arguments are an anonymous object, not a type of this project.
        if (kind == OrderScenario.Dynamic) slip.AddActivity(new Uri("queue:send-receipt"), new { OrderId = orderId, Amount = amount });

        slip.AddActivity(new ConfirmOrderArgs { OrderId = orderId });
    }, token: token);

    return Results.Accepted($"/orders/{orderId}", new { orderId, trackingNumber, scenario = kind });
});

app.Run();
