using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace FxLink.IntegrationTests.Support;

// The NATS server (JetStream on) the NATS tests talk to: one container for the whole run, started by the first test that
// needs it and removed when the process ends.
//
// To use a server that is already running set FXLINK_NATS_HOST and FXLINK_NATS_PORT; no container is started then. A
// server that cannot be reached fails the test: it never counts as a pass.
public static class NatsBroker
{
    private static readonly Lazy<Task<Endpoint>> Started = new(StartAsync);

    public static string Host => Current.Host;
    public static int Port => Current.Port;
    public static string Url => $"nats://{Host}:{Port}";

    public static async Task EnsureAsync() => await Started.Value;

    private static Endpoint Current => Started.Value.IsCompletedSuccessfully
        ? Started.Value.Result
        : throw new InvalidOperationException("Call NatsBroker.EnsureAsync() before using the server.");

    private static async Task<Endpoint> StartAsync()
    {
        if (Environment.GetEnvironmentVariable("FXLINK_NATS_HOST") is { Length: > 0 } host)
        {
            var external = new Endpoint(host, int.Parse(Environment.GetEnvironmentVariable("FXLINK_NATS_PORT") ?? "4222"));
            if (!await LocalBrokers.IsReachableAsync(external.Host, external.Port, TimeSpan.FromSeconds(10)))
                throw new InvalidOperationException(
                    $"NATS at {external.Host}:{external.Port} (FXLINK_NATS_HOST) is not reachable.");
            return external;
        }

        var container = new ContainerBuilder("nats:2.12-alpine")
            .WithPortBinding(4222, true)
            .WithCommand("-js") // JetStream, which FxLink.Nats requires
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Server is ready"))
            .Build();
        ProcessLifetime.Dispose(container);
        await container.StartAsync();
        return new Endpoint(container.Hostname, container.GetMappedPublicPort(4222));
    }

    private sealed record Endpoint(string Host, int Port);
}
