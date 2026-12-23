using FxLink.Abstractions.JobService;
using FxLink.Contexts;
using JobConsumer.Contracts;

namespace JobConsumer.Videos;

// A job consumer runs long work outside the message's lifetime, one job at a time (see ConcurrentMessageLimit).
public sealed class ConvertVideoConsumer(ILogger<ConvertVideoConsumer> logger) : IJobConsumer<IConvertVideo>
{
    public async Task RunAsync(IJobConsumeContext<IConvertVideo> context)
    {
        var job = context.Job;
        logger.LogInformation("[Videos] Converting {VideoPath} ({Seconds}s)", job.VideoPath, job.Seconds);

        // The token is cancelled when the job is cancelled, times out, or the service stops.
        for (var second = 1; second <= job.Seconds; second++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), context.CancellationToken);
            await context.SetJobProgressAsync(second, job.Seconds); // visible to the job's state machine
        }

        logger.LogInformation("[Videos] Converted {VideoPath}", job.VideoPath);
    }
}
