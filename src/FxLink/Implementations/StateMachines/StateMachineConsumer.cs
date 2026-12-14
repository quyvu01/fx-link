using FxLink.Abstractions;
using FxLink.Abstractions.StateMachine;
using FxLink.Contexts;
using FxLink.Exceptions;
using FxLink.Extensions;
using FxLink.StateMachines;
using FxLink.Wrappers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FxLink.Implementations.StateMachines;

public sealed class StateMachineConsumer<TMessage>(IServiceProvider serviceProvider)
    : IConsumer<TMessage> where TMessage : class
{
    private static Type _stateObserverType;

    public async Task ConsumeAsync(IConsumeContext<TMessage> context, CancellationToken token = default)
    {
        try
        {
            var consumerType = context.GetPayload<ConsumerContextWrapped>().ConsumerType;
            if (serviceProvider.GetService(consumerType) is IStateMachine stateMachine)
            {
                await stateMachine.RaiseEventAsync(context, token);
                var instanceType = ((IStateMachineInternal)stateMachine).InstanceType;
                var statMachineObserverType = _stateObserverType ??= typeof(IStateMachineObserver<>)
                    .MakeGenericType(instanceType);
                var stateMachineObserver = (StateMachineObserver)serviceProvider
                    .GetRequiredService(statMachineObserverType);
                await stateMachineObserver.StateChangedInternalAsync(context, token);
            }
        }
        catch (Exception e)
        {
            if (context.IsRequestAsPublisher())
            {
                if (context.RequesterId is not { } requesterId) return;
                var client = serviceProvider.GetRequiredService<IClientConnector<Result<TMessage>>>();
                await client.SendAsync(Result<TMessage>.Failed(e), new ResponseContext(context, requesterId), token);
                return;
            }

            var logger = serviceProvider.GetService<ILogger<StateMachineConsumer<TMessage>>>();
            switch (e)
            {
                case StateMachineException.InstanceMustBeInitializedFirst:
                    logger?.LogError("State machine instance must be initialized fist for context: {@Message}",
                        context);
                    return;
                case StateMachineException.EventNotDeclaredForState ex:
                    logger?.LogError(ex.Message);
                    if (context.RequesterId is not { } requesterId) return;
                    var client = serviceProvider.GetRequiredService<IClientConnector<Result<TMessage>>>();
                    await client.SendAsync(Result<TMessage>.Failed(ex), new ResponseContext(context, requesterId),
                        token);
                    return;
            }

            throw;
        }
    }
}