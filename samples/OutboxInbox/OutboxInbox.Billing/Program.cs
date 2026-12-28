using Samples.Telemetry;
using FxLink.EntityFramework.Extensions;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using Microsoft.EntityFrameworkCore;
using OutboxInbox.Billing;

var builder = WebApplication.CreateBuilder(args);
builder.AddSampleTelemetry("OutboxInbox.Billing");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new() { Title = "OutboxInbox.Billing", Version = "v1" }));

var connectionString = builder.Configuration.GetConnectionString("Db") ??
    "Host=localhost;Port=5432;Username=postgres;Password=postgres;Database=fxlink_billing";
builder.Services.AddDbContext<BillingDbContext>(o => o.UseNpgsql(connectionString));

builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink"));

    // A message that was already handled by a consumer (a redelivery after a crash or a lost ack) is skipped.
    opts.UseInbox(inbox =>
    {
        inbox.EntityFrameworkInbox(ef => ef.AddDbContext<BillingDbContext>());
        inbox.Options(o =>
        {
            o.ClaimDuration = TimeSpan.FromMinutes(5);
            o.ClaimRenewInterval = TimeSpan.FromMinutes(2);
        });
    });
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<BillingDbContext>().Database.Migrate();

app.MapGet("/invoices", async (BillingDbContext db, CancellationToken token) =>
    await db.Invoices.AsNoTracking().ToListAsync(token));

app.Run();
