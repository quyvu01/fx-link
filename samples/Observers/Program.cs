using FxLink.Abstractions;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using Observers.Consumers;
using Observers.Contracts;
using Observers.Publishers;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();


builder.Services.AddFxLink(opts =>
{
    opts.AddPublishObserver<PublishObserver>();
    opts.AddConsumeObserver<ConsumerObserver>();
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddRabbitMq(config => { config.Host("localhost", "fxlink"); });
});

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.MapPost("/submit",
    async (IPublisher publisher, CancellationToken ct) =>
    {
        await publisher.PublishAsync<IOrderCreated>(new { Name = "Some name" }, ct);
        return "Order created";
    });

app.Run();