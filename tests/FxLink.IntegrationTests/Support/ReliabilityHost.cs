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

// The RabbitMQ virtual host and PostgreSQL database that one or more hosts share. A test that needs two instances of the
// same application, or an application and a process it kills, creates one of these and starts every host on it.
public sealed class ReliabilityEnvironment : IAsyncDisposable
{
    private readonly HttpClient _management;

    private ReliabilityEnvironment(string vhost, string connectionString, HttpClient management)
    {
        Vhost = vhost;
        ConnectionString = connectionString;
        _management = management;
    }

    public string Vhost { get; }
    public string ConnectionString { get; }
    internal HttpClient Management => _management;
    internal string EscapedVhost => Uri.EscapeDataString(Vhost);

    public static async Task<ReliabilityEnvironment> CreateAsync()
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
        return new ReliabilityEnvironment(vhost, connectionString, management);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _management.DeleteAsync($"/api/vhosts/{EscapedVhost}");
        }
        catch
        {
            // The container is removed at the end of the run anyway.
        }

        _management.Dispose();
    }
}

// A complete FxLink application for one test: its own RabbitMQ virtual host (so no other test can read its queues),
// its own PostgreSQL database, and every hosted service the library registers (the broker connector, the outbox
// dispatcher, the cleanup workers) started the way a real host starts them.
//
// Errors the library logs are collected in Errors, so a test can say "and nothing went wrong" instead of only
// "and the message arrived".
public sealed class ReliabilityHost : IAsyncDisposable
{
    private readonly ReliabilityEnvironment _environment;
    private readonly bool _ownsEnvironment;
    private readonly List<IHostedService> _started = [];

    private ReliabilityHost(ServiceProvider services, ReliabilityEnvironment environment, bool ownsEnvironment,
        ErrorLog errors)
    {
        Services = services;
        _environment = environment;
        _ownsEnvironment = ownsEnvironment;
        Errors = errors;
    }

    public ServiceProvider Services { get; }
    public string Vhost => _environment.Vhost;
    public string ConnectionString => _environment.ConnectionString;
    public ErrorLog Errors { get; }

    // configureServices registers what the application owns (its DbContext, the objects tests assert on) and gets the
    // connection string of the test's database; configureFxLink is the AddFxLink callback. Pass an environment to start
    // another instance on the same virtual host and database, and brokerHost/brokerPort to reach the broker through
    // something other than its own address (a proxy that can cut the connection). With waitUntilReady false it returns
    // without waiting for the broker, for a test that starts while the broker is unreachable.
    public static async Task<ReliabilityHost> StartAsync(Action<IServiceCollection, string> configureServices,
        Action<IConfigurator> configureFxLink, Func<IServiceProvider, Task> initialize = null,
        Action<IRabbitMqConfigurator> configureRabbitMq = null, ReliabilityEnvironment environment = null,
        string brokerHost = null, int? brokerPort = null, bool waitUntilReady = true)
    {
        var owns = environment is null;
        environment ??= await ReliabilityEnvironment.CreateAsync();

        var errors = new ErrorLog();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(errors).SetMinimumLevel(LogLevel.Warning));
        configureServices(services, environment.ConnectionString);
        services.AddFxLink(opts =>
        {
            configureFxLink(opts);
            opts.AddRabbitMq(c =>
            {
                c.Host(brokerHost ?? RabbitMqBroker.Host, environment.Vhost, brokerPort ?? RabbitMqBroker.AmqpPort);
                configureRabbitMq?.Invoke(c);
            });
        });

        var host = new ReliabilityHost(services.BuildServiceProvider(), environment, owns, errors);
        try
        {
            if (initialize is not null) await initialize(host.Services);
            await host.StartHostedServicesAsync(waitUntilReady);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }

        return host;
    }

    private async Task StartHostedServicesAsync(bool waitUntilReady)
    {
        foreach (var hosted in Services.GetServices<IHostedService>())
        {
            await hosted.StartAsync(CancellationToken.None);
            _started.Add(hosted);
        }

        if (waitUntilReady)
            await Services.GetRequiredService<IMessageBrokerConnector>().ReadyAsync().WaitAsync(TimeSpan.FromSeconds(30));
    }

    // Names of the queues in this host's virtual host.
    public async Task<IReadOnlyList<string>> QueueNamesAsync()
    {
        using var queues = JsonDocument.Parse(await _environment.Management.GetStringAsync($"/api/queues/{_environment.EscapedVhost}"));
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
        var response = await _environment.Management.GetAsync($"/api/queues/{_environment.EscapedVhost}/{Uri.EscapeDataString(queue)}");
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
        if (_ownsEnvironment) await _environment.DisposeAsync();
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
