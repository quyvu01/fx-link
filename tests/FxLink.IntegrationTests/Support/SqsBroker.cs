using System.Net;
using System.Net.Sockets;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace FxLink.IntegrationTests.Support;

// The LocalStack (SNS and SQS) the SQS tests talk to: one container for the whole run, started by the first test that
// needs it and removed when the process ends.
//
// LocalStack puts its own address into the queue URLs it returns, so it has to be told the port it is reached on. That
// is why the port is chosen here before the container starts instead of letting Docker pick one, and why SNS needs path
// style endpoints: with the wrong host or port in them, nothing a test publishes would ever be received.
//
// To use a LocalStack that is already running set FXLINK_LOCALSTACK_URL (for example http://localhost:4567); no container
// is started then, and that LocalStack must have been started with the settings below. A server that cannot be reached
// fails the test: it never counts as a pass.
public static class SqsBroker
{
    private static readonly Lazy<Task<string>> Started = new(StartAsync);

    public static string Url => Started.Value.IsCompletedSuccessfully
        ? Started.Value.Result
        : throw new InvalidOperationException("Call SqsBroker.EnsureAsync() before using LocalStack.");

    public static async Task EnsureAsync() => await Started.Value;

    private static async Task<string> StartAsync()
    {
        if (Environment.GetEnvironmentVariable("FXLINK_LOCALSTACK_URL") is { Length: > 0 } url)
        {
            var uri = new Uri(url);
            if (!await LocalBrokers.IsReachableAsync(uri.Host, uri.Port, TimeSpan.FromSeconds(10)))
                throw new InvalidOperationException($"LocalStack at {url} (FXLINK_LOCALSTACK_URL) is not reachable.");
            return url.TrimEnd('/');
        }

        var port = FreePort();
        var container = new ContainerBuilder("localstack/localstack:3")
            .WithPortBinding(port, 4566)
            .WithEnvironment("SERVICES", "sns,sqs")
            .WithEnvironment("DEFAULT_REGION", "us-east-1")
            .WithEnvironment("LOCALSTACK_HOST", $"localhost:{port}")
            .WithEnvironment("SQS_ENDPOINT_STRATEGY", "path")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready\\."))
            .Build();
        ProcessLifetime.Dispose(container);
        await container.StartAsync();
        return $"http://localhost:{port}";
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
