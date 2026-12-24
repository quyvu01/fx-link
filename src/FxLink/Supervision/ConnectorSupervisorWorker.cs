using FxLink.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FxLink.Supervision;

// Supervises the one broker connector of the application: starts it, restarts it when it faults, and reports a faulted
// connector to the connection monitor. Every transport registers this same worker.
internal sealed class ConnectorSupervisorWorker(
    IMessageBrokerConnector connector,
    ILogger<ConnectorSupervisorWorker> logger,
    IServiceProvider serviceProvider,
    ISupervisorOptions options)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var serverId = connector.GetType().Name;
        var supervisor = new ServerSupervisor(options, serviceProvider.GetService<ILogger<ServerSupervisor>>(),
            serviceProvider.GetService<IBrokerConnectionMonitor>());

        supervisor.ServerHealthChanged += OnServerHealthChanged;

        try
        {
            supervisor.RegisterServer(serverId, connector);
            await supervisor.StartAsync(stoppingToken);

            // Wait until cancellation
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Supervisor of {Server} shutting down...", serverId);
        }
        finally
        {
            await supervisor.StopAsync(CancellationToken.None);
            supervisor.ServerHealthChanged -= OnServerHealthChanged;
            await supervisor.DisposeAsync();
        }
    }

    private void OnServerHealthChanged(object sender, ServerHealthChangedEventArgs e)
    {
        var logLevel = e.NewHealth switch
        {
            ServerHealth.Healthy => LogLevel.Information,
            ServerHealth.Degraded => LogLevel.Warning,
            ServerHealth.Unhealthy => LogLevel.Warning,
            ServerHealth.CircuitOpen => LogLevel.Error,
            ServerHealth.Stopped => LogLevel.Critical,
            _ => LogLevel.Information
        };

        logger.Log(logLevel, e.Exception, "Server {ServerId} health: {Previous} -> {New}",
            e.ServerId, e.PreviousHealth, e.NewHealth);
    }
}
