using FxLink.Abstractions;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using PubSub.Contracts;

var builder = WebApplication.CreateBuilder(args);

// The publisher needs no consumer: it only knows the message and the broker.
builder.Services.AddFxLink(opts => opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "/")));

var app = builder.Build();

app.MapPost("/orders", async (string customer, decimal total, IPublisher publisher, CancellationToken token) =>
{
    var order = new OrderPlaced { OrderId = Guid.NewGuid(), Customer = customer, Total = total };

    // One publish, and every service that consumes OrderPlaced receives its own copy.
    await publisher.PublishAsync(order, token);
    return Results.Accepted($"/orders/{order.OrderId}", order);
});

app.Run();
