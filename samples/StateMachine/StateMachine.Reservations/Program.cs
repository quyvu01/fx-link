using Samples.Telemetry;
using FxLink.Abstractions;
using FxLink.EntityFramework.Extensions;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using Microsoft.EntityFrameworkCore;
using StateMachine.Contracts;
using StateMachine.Reservations;

var builder = WebApplication.CreateBuilder(args);
builder.AddSampleTelemetry("StateMachine.Reservations");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new() { Title = "StateMachine.Reservations", Version = "v1" }));

// PostgreSQL (samples/docker-compose.yml): the instances live in the fxlink_reservations database, created at startup.
var connectionString = builder.Configuration.GetConnectionString("Db") ??
    "Host=localhost;Port=5432;Username=postgres;Password=postgres;Database=fxlink_reservations";
builder.Services.AddDbContext<ReservationDbContext>(o => o.UseNpgsql(connectionString));

builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink"));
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

app.UseSwagger();
app.UseSwaggerUI();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<ReservationDbContext>().Database.Migrate();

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
