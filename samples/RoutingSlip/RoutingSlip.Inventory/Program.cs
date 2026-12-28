using Samples.Telemetry;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using RoutingSlip.Inventory;

var builder = Host.CreateApplicationBuilder(args);
builder.AddSampleTelemetry("RoutingSlip.Inventory");

builder.Services.AddFxLink(opts =>
{
    // The activities this service owns. The slip is not run from here: it only executes and compensates its step.
    opts.AddRoutingSlip(slip => slip.AddActivity<ReserveStockActivity>());
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink"));
});

builder.Build().Run();
