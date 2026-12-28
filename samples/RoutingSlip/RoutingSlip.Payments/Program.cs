using Samples.Telemetry;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using RoutingSlip.Payments;

var builder = Host.CreateApplicationBuilder(args);
builder.AddSampleTelemetry("RoutingSlip.Payments");

builder.Services.AddFxLink(opts =>
{
    opts.AddRoutingSlip(slip => slip
        .AddActivity<ChargeCardActivity>()
        .AddActivity<ReviewPaymentActivity>());
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink"));
});

builder.Build().Run();
