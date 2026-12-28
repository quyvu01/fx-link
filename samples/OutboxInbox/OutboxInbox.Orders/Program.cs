using Samples.Telemetry;
using FxLink.Abstractions;
using FxLink.EntityFramework.Extensions;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using Microsoft.EntityFrameworkCore;
using OutboxInbox.Contracts;
using OutboxInbox.Orders;

var builder = WebApplication.CreateBuilder(args);
builder.AddSampleTelemetry("OutboxInbox.Orders");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new() { Title = "OutboxInbox.Orders", Version = "v1" }));

var connectionString = builder.Configuration.GetConnectionString("Db") ??
    "Host=localhost;Port=5432;Username=postgres;Password=postgres;Database=fxlink_orders";
builder.Services.AddDbContext<OrdersDbContext>(o => o.UseNpgsql(connectionString));

builder.Services.AddFxLink(opts =>
{
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink"));

    // PublishAsync no longer talks to the broker: it adds the message to OrdersDbContext, and a background
    // dispatcher sends what was committed, in order per correlation id.
    opts.UseOutbox(outbox =>
    {
        outbox.EntityFrameworkOutbox(ef => ef.AddDbContext<OrdersDbContext>());
        outbox.DispatcherOptions(d => d.PollInterval = TimeSpan.FromSeconds(1));
    });
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Database.Migrate();

// The order and its OrderPlaced message are saved together, or not at all.
app.MapPost("/orders", async (string customer, decimal total, bool? crash, OrdersDbContext db, IPublisher publisher,
    CancellationToken token) =>
{
    var order = new Order { Id = Guid.NewGuid(), Customer = customer, Total = total };
    db.Orders.Add(order);
    await publisher.PublishAsync(new OrderPlaced { OrderId = order.Id, Customer = customer, Total = total }, token);

    // Fails between "publish" and "commit": with a direct publish the message would already be gone to the broker.
    // With the outbox nothing was written yet, so neither the order nor the message exists.
    if (crash == true) throw new InvalidOperationException("Crashed before SaveChanges");

    await db.SaveChangesAsync(token);
    return Results.Accepted($"/orders/{order.Id}", order);
});

app.MapGet("/orders", async (OrdersDbContext db, CancellationToken token) =>
    await db.Orders.AsNoTracking().OrderBy(o => o.Customer).ToListAsync(token));

app.Run();
