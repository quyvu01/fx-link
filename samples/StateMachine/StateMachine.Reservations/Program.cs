using FxLink.Abstractions;
using FxLink.EntityFramework.Extensions;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using Microsoft.EntityFrameworkCore;
using StateMachine.Contracts;
using StateMachine.Reservations;

var builder = WebApplication.CreateBuilder(args);

// SQLite: the instances live in reservations.db next to the executable, created at startup.
builder.Services.AddDbContext<ReservationDbContext>(o => o.UseSqlite("Data Source=reservations.db"));

builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "/"));
    opts.UseRabbitMqDelayScheduler(); // Schedule(...) needs a delayed message exchange

    opts.AddStateMachines(machines =>
    {
        machines.AddActivitiesFromAssemblies(typeof(Program).Assembly);
        machines.Of<ReservationStateMachine>(cfg =>
        {
            cfg.ConnectStateObserver<ReservationStateObserver>();
            cfg.EntityFrameworkRepository(ef =>
            {
                ef.DbContextFactory(sp => sp.GetRequiredService<ReservationDbContext>());
                ef.UseConcurrencyMode(mode => mode.Optimistic());
            });
        });
    });
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<ReservationDbContext>().Database.EnsureCreated();

app.MapPost("/reservations", async (Guid? orderId, string sku, int quantity, IPublisher publisher, CancellationToken token) =>
{
    var id = orderId ?? Guid.NewGuid();
    await publisher.PublishAsync(new ReserveStock { OrderId = id, Sku = sku, Quantity = quantity }, token);
    return Results.Accepted($"/reservations/{id}", new { orderId = id });
});

app.MapPost("/reservations/{orderId:guid}/confirm", async (Guid orderId, IPublisher publisher, CancellationToken token) =>
{
    await publisher.PublishAsync(new ConfirmReservation { OrderId = orderId }, token);
    return Results.Accepted();
});

app.MapPost("/reservations/{orderId:guid}/release", async (Guid orderId, int quantity, IPublisher publisher,
    CancellationToken token) =>
{
    await publisher.PublishAsync(new ReleaseStock { OrderId = orderId, Quantity = quantity }, token);
    return Results.Accepted();
});

// Reads the instance through the state machine, which answers the request.
app.MapGet("/reservations/{orderId:guid}", async (Guid orderId, IRequester<GetReservation> requester,
    CancellationToken token) =>
{
    var response = await requester.RequestAsync<ReservationView>(new GetReservation { OrderId = orderId }, token);
    return Results.Ok(response.Message);
});

app.Run();
