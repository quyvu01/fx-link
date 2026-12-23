using System.Net.Sockets;

namespace FxLink.IntegrationTests.Support;

// Reachability of a broker that is started outside the tests (NATS and LocalStack for now; RabbitMQ and PostgreSQL are
// started by the tests themselves, see RabbitMqBroker and PostgresDatabase). A broker that is not there fails the
// test, because a test that returns early without testing anything is reported as a pass.
public static class LocalBrokers
{
    public static async Task<bool> IsReachableAsync(string host, int port, TimeSpan? timeout = null)
    {
        using var client = new TcpClient();
        try
        {
            var connectTask = client.ConnectAsync(host, port);
            var completed = await Task.WhenAny(connectTask, Task.Delay(timeout ?? TimeSpan.FromSeconds(2)));
            return completed == connectTask && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public static async Task RequireAsync(string host, int port, string name)
    {
        if (!await IsReachableAsync(host, port))
            throw new InvalidOperationException(
                $"{name} is not reachable at {host}:{port}. These tests need it running; they do not skip.");
    }
}
