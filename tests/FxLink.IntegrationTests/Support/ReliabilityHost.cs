using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using FxLink.RabbitMq.Registries;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace FxLink.IntegrationTests.Support;

// A complete FxLink application for one test: its own RabbitMQ virtual host (so no other test can read its queues),
// its own PostgreSQL database, and every hosted service the library registers (the broker connector, the outbox
// dispatcher, the cleanup workers) started the way a real host starts them.
//
// Errors the library logs are collected in Errors, so a test can say "and nothing went wrong" instead of only
// "and the message arrived".
public sealed class ReliabilityHost : IAsyncDisposable
{
    private readonly string _escapedVhost;
    private readonly HttpClient _management;
    private readonly List<IHostedService> _started = [];

    private ReliabilityHost(ServiceProvider services, string vhost, string connectionString, HttpClient management,
        ErrorLog errors)
    {
        Services = services;
        Vhost = vhost;
        ConnectionString = connectionString;
        _management = management;
        _escapedVhost = Uri.EscapeDataString(vhost);
        Errors = errors;
    }

    public ServiceProvider Services { get; }
    public string Vhost { get; }
    public string ConnectionString { get; }
    public ErrorLog Errors { get; }

    // configureServices registers what the application owns (its DbContext, the objects tests assert on) and gets the
    // connection string of the test's database; configureFxLink is the AddFxLink callback.
    public static async Task<ReliabilityHost> StartAsync(Action<IServiceCollection, string> configureServices,
        Action<IConfigurator> configureFxLink, Func<IServiceProvider, Task> initialize = null,
        Action<IRabbitMqConfigurator> configureRabbitMq = null)
    {
        await RabbitMqBroker.EnsureAsync();
        var connectionString = await PostgresDatabase.CreateDatabaseAsync();

        var vhost = $"fxlink-reliability-{Guid.NewGuid():N}";
        var management = new HttpClient { BaseAddress = new Uri(RabbitMqBroker.ManagementUrl) };
        management.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            RabbitMqBroker.ManagementAuthorization);
        var escaped = Uri.EscapeDataString(vhost);
        (await management.PutAsync($"/api/vhosts/{escaped}", new StringContent("{}", Encoding.UTF8, "application/json")))
            .EnsureSuccessStatusCode();
        (await management.PutAsync($"/api/permissions/{escaped}/guest",
                new StringContent("""{"configure":".*","write":".*","read":".*"}""", Encoding.UTF8,
                    "application/json")))
            .EnsureSuccessStatusCode();

        var errors = new ErrorLog();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(errors).SetMinimumLevel(LogLevel.Warning));
        configureServices(services, connectionString);
        services.AddFxLink(opts =>
        {
            configureFxLink(opts);
            opts.AddRabbitMq(c =>
            {
                c.Host(RabbitMqBroker.Host, vhost, RabbitMqBroker.AmqpPort);
                configureRabbitMq?.Invoke(c);
            });
        });

        var host = new ReliabilityHost(services.BuildServiceProvider(), vhost, connectionString, management, errors);
        try
        {
            if (initialize is not null) await initialize(host.Services);
            await host.StartHostedServicesAsync();
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }

        return host;
    }

    private async Task StartHostedServicesAsync()
    {
        foreach (var hosted in Services.GetServices<IHostedService>())
        {
            await hosted.StartAsync(CancellationToken.None);
            _started.Add(hosted);
        }

        await Services.GetRequiredService<IMessageBrokerConnector>().ReadyAsync().WaitAsync(TimeSpan.FromSeconds(30));
    }

    // Names of the queues in this host's virtual host.
    public async Task<IReadOnlyList<string>> QueueNamesAsync()
    {
        using var queues = JsonDocument.Parse(await _management.GetStringAsync($"/api/queues/{_escapedVhost}"));
        return queues.RootElement.EnumerateArray().Select(q => q.GetProperty("name").GetString()).ToList();
    }

    // The queue of a consumer: the shortest name that contains the consumer's type name (its dead-letter and retry
    // queues have longer ones).
    public async Task<string> QueueOfAsync(Type consumerType)
    {
        string name = null;
        await Polling.WaitUntilAsync(() =>
        {
            name = QueueNamesAsync().GetAwaiter().GetResult()
                .Where(n => n.Contains(consumerType.Name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n.Length).FirstOrDefault();
            return name is not null;
        }, TimeSpan.FromSeconds(20), pollMs: 200);
        return name;
    }

    // How many messages wait in a queue (0 when the queue does not exist).
    public async Task<int> MessageCountAsync(string queue)
    {
        var response = await _management.GetAsync($"/api/queues/{_escapedVhost}/{Uri.EscapeDataString(queue)}");
        if (!response.IsSuccessStatusCode) return 0;
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("messages", out var messages) ? messages.GetInt32() : 0;
    }

    // Puts a message on a consumer's queue the way the broker client would, with the id the caller chooses, so a test can
    // deliver the same message twice (what a lost ack or a redelivery looks like to a consumer).
    public async Task DeliverAsync<TMessage>(string queue, TMessage message, Guid messageId, int times = 1)
        where TMessage : class
    {
        var factory = new ConnectionFactory { HostName = RabbitMqBroker.Host, Port = RabbitMqBroker.AmqpPort, VirtualHost = Vhost };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            message,
            context = new { messageId, correlationId = Guid.NewGuid(), headers = new { } }
        }, MessagingConstants.JsonSerializerOptions));
        for (var i = 0; i < times; i++)
            await channel.BasicPublishAsync(string.Empty, queue, mandatory: true,
                new BasicProperties { Type = typeof(TMessage).AssemblyQualifiedName }, body);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var hosted in Enumerable.Reverse(_started))
            try
            {
                await hosted.StopAsync(CancellationToken.None);
            }
            catch
            {
                // Shutting down a host whose broker is gone is not what the test is about.
            }

        await Services.DisposeAsync();
        try
        {
            await _management.DeleteAsync($"/api/vhosts/{_escapedVhost}");
        }
        catch
        {
            // The container is removed at the end of the run anyway.
        }

        _management.Dispose();
    }

    // Collects the errors the library logs (not the ones EF Core logs about commands the library expects to fail).
    public sealed class ErrorLog : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _entries = new();

        public IReadOnlyList<string> Entries => _entries.ToArray();

        public ILogger CreateLogger(string categoryName) => new Collector(categoryName, _entries);

        public void Dispose()
        {
        }

        private sealed class Collector(string category, ConcurrentQueue<string> entries) : ILogger
        {
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
                Func<TState, Exception, string> formatter)
            {
                if (logLevel < LogLevel.Error) return;
                // EF Core logs a failed command as an error even when the caller expects it and handles it: the inbox
                // claims a message by inserting its record and treats a duplicate key as "someone else has it".
                if (category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)) return;
                entries.Enqueue($"{category}: {formatter(state, exception)} {exception?.GetType().Name} {exception?.Message}");
            }
        }
    }
}
