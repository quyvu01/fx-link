using DotNet.Testcontainers.Builders;
using Testcontainers.RabbitMq;

namespace FxLink.IntegrationTests.Support;

// The RabbitMQ every test in this project talks to: one container for the whole run, started by the first test that
// needs it and removed when the process ends. The image is the one with the delayed-message exchange plugin, which
// retries and schedules need.
//
// To use a broker that is already running (a CI service container, a shared one) set FXLINK_RABBITMQ_HOST,
// FXLINK_RABBITMQ_AMQP_PORT and FXLINK_RABBITMQ_MANAGEMENT_PORT; no container is started then. A broker that cannot
// be reached fails the test: it never counts as a pass.
public static class RabbitMqBroker
{
    private const string Image = "masstransit/rabbitmq:latest";
    private const string User = "guest";
    private const string Password = "guest";

    private static readonly Lazy<Task<Endpoint>> Started = new(StartAsync);

    public static string Host => Current.Host;
    public static int AmqpPort => Current.AmqpPort;
    public static int ManagementPort => Current.ManagementPort;
    public static string ManagementUrl => $"http://{Host}:{ManagementPort}";
    public static string ManagementAuthorization => Convert.ToBase64String(
        System.Text.Encoding.UTF8.GetBytes($"{User}:{Password}"));

    // Starts the broker (once) and waits until it accepts connections. Every test calls this first.
    public static async Task EnsureAsync() => await Started.Value;

    private static Endpoint Current => Started.Value.IsCompletedSuccessfully
        ? Started.Value.Result
        : throw new InvalidOperationException("Call RabbitMqBroker.EnsureAsync() before using the broker.");

    private static async Task<Endpoint> StartAsync()
    {
        if (Environment.GetEnvironmentVariable("FXLINK_RABBITMQ_HOST") is { Length: > 0 } host)
        {
            var external = new Endpoint(host,
                int.Parse(Environment.GetEnvironmentVariable("FXLINK_RABBITMQ_AMQP_PORT") ?? "5672"),
                int.Parse(Environment.GetEnvironmentVariable("FXLINK_RABBITMQ_MANAGEMENT_PORT") ?? "15672"));
            if (!await LocalBrokers.IsReachableAsync(external.Host, external.AmqpPort, TimeSpan.FromSeconds(10)))
                throw new InvalidOperationException(
                    $"RabbitMQ at {external.Host}:{external.AmqpPort} (FXLINK_RABBITMQ_HOST) is not reachable.");
            return external;
        }

        var container = new RabbitMqBuilder(Image)
            .WithUsername(User)
            .WithPassword(Password)
            .WithPortBinding(15672, true) // the management API: tests create vhosts and read queues through it
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r
                .ForPort(15672).ForPath("/api/overview").WithBasicAuthentication(User, Password)))
            .Build();
        ProcessLifetime.Dispose(container);
        await container.StartAsync();
        return new Endpoint(container.Hostname, container.GetMappedPublicPort(5672),
            container.GetMappedPublicPort(15672));
    }

    private sealed record Endpoint(string Host, int AmqpPort, int ManagementPort);
}
