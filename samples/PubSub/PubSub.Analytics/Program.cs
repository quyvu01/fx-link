using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using PubSub.Analytics;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink"));
});

builder.Build().Run();
