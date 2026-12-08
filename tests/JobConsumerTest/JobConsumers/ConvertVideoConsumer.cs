using FxLink.Abstractions.JobService;
using FxLink.Contexts;

namespace JobConsumerTest.JobConsumers;

public sealed class ConvertVideoConsumer(ILogger<ConvertVideoConsumer> logger) : IJobConsumer<IConvertVideoRequest>
{
    public async Task RunAsync(IJobConsumeContext<IConvertVideoRequest> context)
    {
        logger.LogInformation("Start converting video!");
        await Task.Delay(TimeSpan.FromSeconds(15), context.CancellationToken); // Video converting simulation
        logger.LogInformation("Video converted!");
    }
}