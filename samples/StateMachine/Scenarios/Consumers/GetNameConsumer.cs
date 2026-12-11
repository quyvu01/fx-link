using FxLink.Abstractions;
using FxLink.Contexts;
using StateMachine.Scenarios.Events;

namespace StateMachine.Scenarios.Consumers;

public sealed class GetNameConsumer(ILogger<GetNameConsumer> logger) : IConsumer<IGetName>
{
    public async Task ConsumeAsync(IConsumeContext<IGetName> context, CancellationToken token = default)
    {
        logger.LogInformation("Received: {@Context}", context.Message);
        await Task.Delay(TimeSpan.FromSeconds(1), token);
        // throw new Exception("Test throw exception!!!");
        await context.ResponseAsync<INameResponse>(context.Message, token);
    }
}