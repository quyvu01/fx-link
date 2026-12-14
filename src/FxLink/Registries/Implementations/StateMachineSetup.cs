using FxLink.Abstractions.StateMachine;
using FxLink.Extensions;
using FxLink.Implementations.StateMachines;
using FxLink.StateMachines;
using Microsoft.Extensions.DependencyInjection;

namespace FxLink.Registries.Implementations;

internal sealed class StateMachineSetup(IServiceCollection services, Type stateMachineType) : IStateMachineSetup
{
    public Type StateMachineType { get; } = stateMachineType;
    public IServiceCollection Services => services;

    public void InMemoryRepository()
    {
        services.AddSingleton(typeof(IStateMachineInstanceRepository<>),
            typeof(StateMachineInstanceInMemoryRepository<>));
    }

    public void ConnectStateObserver<TStateObserver>() where TStateObserver : IStateObserver
    {
        var stateObserverType = typeof(TStateObserver);
        var stateMachineType = StateMachineType.GetGenericBaseType(typeof(StateMachine<>));
        ArgumentNullException.ThrowIfNull(stateMachineType);
        var instanceType = stateMachineType.GetGenericArguments()[0];
        var serviceType = stateObserverType.GetInterfaces()
            .Where(a => a.IsGenericType && a.GetGenericTypeDefinition() == typeof(IStateObserver<>))
            .FirstOrDefault(a => a.GetGenericArguments()[0] == instanceType);
        if (serviceType is null)
            throw new ArgumentException(
                $"The type {stateObserverType} does not implement IStateObserver interface."); // Todo: move to FxLink Exception
        Services.AddScoped(serviceType, stateObserverType);
    }
}