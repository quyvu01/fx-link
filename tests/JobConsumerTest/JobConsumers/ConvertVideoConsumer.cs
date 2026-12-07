using FxLink.Abstractions.JobService;
using FxLink.Contexts;

namespace JobConsumerTest.JobConsumers;

public sealed class ConvertVideoConsumer(ILogger<ConvertVideoConsumer> logger) : IJobConsumer<IConvertVideoRequest>
{
    public async Task RunAsync(IJobConsumeContext<IConvertVideoRequest> context)
    {
        logger.LogInformation("Start converting video!");
        await Task.Delay(TimeSpan.FromSeconds(5)); // Video converting similation
    }
}