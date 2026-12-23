using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Contexts;
using FxLink.EntityFramework.Extensions;
using FxLink.Extensions;
using FxLink.IntegrationTests.Support;
using FxLink.Registries;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.IntegrationTests.Reliability;

// What the inbox promises, proven on real RabbitMQ and PostgreSQL: a message that reaches a consumer more than once
// (a lost ack, a redelivery after a crash) is handled once.
[Trait("Broker", "RabbitMq")]
[Trait("Database", "Postgres")]
[Trait("Guarantee", "Inbox")]
public class InboxReliabilityTests
{
    public sealed class BillingDbContext(DbContextOptions<BillingDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddInboxRecordEntity();
            base.OnModelCreating(modelBuilder);
        }
    }

    public sealed class InboxInvoice
    {
        public Guid InvoiceId { get; set; }
    }

    public sealed class Handled
    {
        public ConcurrentQueue<Guid> Invoices { get; } = new();
    }

    public sealed class InvoiceConsumer(Handled handled) : IConsumer<InboxInvoice>
    {
        public Task ConsumeAsync(IConsumeContext<InboxInvoice> context, CancellationToken token = default)
        {
            handled.Invoices.Enqueue(context.Message.InvoiceId);
            return Task.CompletedTask;
        }
    }

    private static Task<ReliabilityHost> StartAsync(Handled handled) => ReliabilityHost.StartAsync(
        (services, connectionString) =>
        {
            services.AddSingleton(handled);
            services.AddDbContext<BillingDbContext>(o => o.UseNpgsql(connectionString));
        },
        opts =>
        {
            opts.AddConsumer<InvoiceConsumer>();
            opts.UseInbox(inbox => inbox.EntityFrameworkInbox(ef => ef.AddDbContext<BillingDbContext>()));
        },
        async services =>
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BillingDbContext>().Database.EnsureCreatedAsync();
        });

    [Fact]
    public async Task A_message_delivered_three_times_is_handled_once()
    {
        var handled = new Handled();
        await using var host = await StartAsync(handled);
        var queue = await host.QueueOfAsync(typeof(InvoiceConsumer));
        var invoice = new InboxInvoice { InvoiceId = Guid.NewGuid() };

        await host.DeliverAsync(queue, invoice, messageId: Guid.NewGuid(), times: 3);

        await Polling.WaitUntilAsync(() => !handled.Invoices.IsEmpty, TimeSpan.FromSeconds(20));
        await Task.Delay(TimeSpan.FromSeconds(2)); // the two duplicates have been read by now
        handled.Invoices.ToArray().ShouldBe([invoice.InvoiceId]);
        host.Errors.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Different_messages_are_each_handled_even_when_their_contents_are_equal()
    {
        var handled = new Handled();
        await using var host = await StartAsync(handled);
        var queue = await host.QueueOfAsync(typeof(InvoiceConsumer));
        var invoice = new InboxInvoice { InvoiceId = Guid.NewGuid() };

        await host.DeliverAsync(queue, invoice, messageId: Guid.NewGuid());
        await host.DeliverAsync(queue, invoice, messageId: Guid.NewGuid());

        await Polling.WaitUntilAsync(() => handled.Invoices.Count >= 2, TimeSpan.FromSeconds(20));
        handled.Invoices.Count.ShouldBe(2);
        host.Errors.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_message_handled_before_a_restart_is_not_handled_again_after_it()
    {
        var handled = new Handled();
        var messageId = Guid.NewGuid();
        var invoice = new InboxInvoice { InvoiceId = Guid.NewGuid() };

        // The database must outlive the first host, as it does when an application restarts.
        var first = await StartAsync(handled);
        var connectionString = first.ConnectionString;
        var queue = await first.QueueOfAsync(typeof(InvoiceConsumer));
        await first.DeliverAsync(queue, invoice, messageId);
        await Polling.WaitUntilAsync(() => !handled.Invoices.IsEmpty, TimeSpan.FromSeconds(20));
        await first.DisposeAsync();

        await using var second = await ReliabilityHost.StartAsync(
            (services, _) =>
            {
                services.AddSingleton(handled);
                services.AddDbContext<BillingDbContext>(o => o.UseNpgsql(connectionString));
            },
            opts =>
            {
                opts.AddConsumer<InvoiceConsumer>();
                opts.UseInbox(inbox => inbox.EntityFrameworkInbox(ef => ef.AddDbContext<BillingDbContext>()));
            });
        await second.DeliverAsync(await second.QueueOfAsync(typeof(InvoiceConsumer)), invoice, messageId);

        await Task.Delay(TimeSpan.FromSeconds(3));
        handled.Invoices.Count.ShouldBe(1);
        second.Errors.Entries.ShouldBeEmpty();
    }
}
