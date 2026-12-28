using Samples.Telemetry;
using FxLink.Abstractions;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using Pipeline.Contracts;
using Pipeline.Producer;

var builder = WebApplication.CreateBuilder(args);
builder.AddSampleTelemetry("Pipeline.Producer");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new() { Title = "Pipeline.Producer", Version = "v1" }));

builder.Services.AddFxLink(opts =>
{
    opts.AddPublishObserver<PublishObserver>();
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink"));
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

app.MapPost("/payments", async (decimal amount, string behavior, IPublisher publisher, CancellationToken token) =>
{
    var payment = new ChargePayment { PaymentId = Guid.NewGuid(), Amount = amount, Behavior = behavior };
    await publisher.PublishAsync(payment, token);
    return Results.Accepted($"/payments/{payment.PaymentId}", payment);
});

// Publishes through the interface: no class is shared, only the shape of the message.
app.MapPost("/stock", async (string sku, int quantity, IPublisher publisher, CancellationToken token) =>
{
    await publisher.PublishAsync<IStockCounted>(new { Sku = sku, Quantity = quantity }, token);
    return Results.Accepted();
});

app.Run();
