using Samples.Telemetry;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;

var builder = Host.CreateApplicationBuilder(args);
builder.AddSampleTelemetry("StateMachine.Warehouse");

builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink"));
});

builder.Build().Run();
