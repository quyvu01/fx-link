using FxLink.Implementations.JobService.JobStateMachines.Events;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FxLink.Implementations.JobService;

/// <summary>Announces this instance to the JobType state machines, and stops its jobs on shutdown.</summary>
internal sealed class JobHeartbeatService(
    JobRunner runner,
    IEnumerable<JobTypeRegistration> jobTypes,
    ILogger<JobHeartbeatService> logger = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A few beats per timeout, so one lost message does not drop the instance.
        var interval = runner.Settings.HeartbeatTimeout / 5;
        var kind = ConcurrentLimitKind.Configured;
        while (!stoppingToken.IsCancellationRequested)
        {
            await AnnounceAsync(kind, stoppingToken);
            kind = ConcurrentLimitKind.Heartbeat;
            await Task.Delay(interval, stoppingToken);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        // First, so no new slot is handed to this instance. Bounded: with the broker down, publishing would
        // wait for it, and a missed goodbye is covered by the heartbeat timeout anyway.
        using var goodbye = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        goodbye.CancelAfter(TimeSpan.FromSeconds(5));
        await AnnounceAsync(ConcurrentLimitKind.Stopped, goodbye.Token);
        await runner.StopAsync();
    }

    private async Task AnnounceAsync(ConcurrentLimitKind kind, CancellationToken token)
    {
        foreach (var jobType in jobTypes.DistinctBy(x => x.JobTypeId))
        {
            try
            {
                await runner.PublishAsync<ISetConcurrentJobLimit>(new
                {
                    jobType.JobTypeId,
                    runner.InstanceId,
                    runner.Settings.ConcurrentJobLimit,
                    runner.Settings.GlobalConcurrentJobLimit,
                    Kind = kind
                }, token);
            }
            catch (Exception exception)
            {
                logger?.LogWarning(exception, "Unable to publish the job service heartbeat");
            }
        }
    }
}
