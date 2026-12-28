using Samples.Telemetry;
using FxLink.Abstractions;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using PubSub.Contracts;

var builder = WebApplication.CreateBuilder(args);
builder.AddSampleTelemetry("PubSub.Publisher");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new() { Title = "PubSub.Publisher", Version = "v1" }));

// The publisher needs no consumer: it only knows the message and the broker.
builder.Services.AddFxLink(opts => opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink")));

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

app.MapPost("/orders", async (string customer, decimal total, IPublisher publisher, CancellationToken token) =>
{
    var order = new OrderPlaced { OrderId = Guid.NewGuid(), Customer = customer, Total = total };

    // One publish, and every service that consumes OrderPlaced receives its own copy.
    await publisher.PublishAsync(order, token);
    return Results.Accepted($"/orders/{order.OrderId}", order);
});

app.Run();
