using FxLink.Abstractions;
using FxLink.EntityFramework.Extensions;
using FxLink.Extensions;
using FxLink.IntegrationTests.Contracts;
using FxLink.RabbitMq.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// usage: CrashHost <connection string> <virtual host> <broker host> <broker port> <orders>
//
// Commits <orders> orders to the outbox, one transaction each, while the outbox dispatcher runs, prints COMMITTED when
// the last one is saved and then keeps dispatching until the test kills the process.
var connectionString = args[0];
var vhost = args[1];
var brokerHost = args[2];
var brokerPort = int.Parse(args[3]);
var orders = int.Parse(args[4]);

var builder = Host.CreateApplicationBuilder();
builder.Logging.ClearProviders();
builder.Services.AddDbContext<CrashDbContext>(o => o.UseNpgsql(connectionString));
builder.Services.AddFxLink(opts =>
{
    opts.AddRabbitMq(c => c.Host(brokerHost, vhost, brokerPort));
    opts.UseOutbox(outbox =>
    {
        outbox.EntityFrameworkOutbox(ef => ef.AddDbContext<CrashDbContext>());
        outbox.DispatcherOptions(d =>
        {
            d.PollInterval = TimeSpan.FromMilliseconds(20);
            d.LeaseDuration = TimeSpan.FromSeconds(2);
            d.LeaseRenewInterval = TimeSpan.FromMilliseconds(500);
        });
    });
});

using var host = builder.Build();
await host.StartAsync();

for (var i = 0; i < orders; i++)
{
    await using var scope = host.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<IPublisher>().PublishAsync(new CrashOrder { OrderId = Guid.NewGuid() });
    await scope.ServiceProvider.GetRequiredService<CrashDbContext>().SaveChangesAsync();
}

Console.WriteLine("COMMITTED");
await Task.Delay(Timeout.Infinite);

public sealed class CrashDbContext(DbContextOptions<CrashDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddOutboxMessageEntity();
        base.OnModelCreating(modelBuilder);
    }
}
