using Samples.Telemetry;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using Pipeline.Worker;

var builder = Host.CreateApplicationBuilder(args);
builder.AddSampleTelemetry("Pipeline.Worker");

builder.Services.AddFxLink(opts =>
{
    opts.AddConsumeObserver<ConsumeObserver>();
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddConsumerDefinitionsFromAssemblies(typeof(Program).Assembly); // retry and batching are set there
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink"));
    opts.UseRabbitMqDelayScheduler(); // retries wait on the delayed exchange
});

builder.Build().Run();
