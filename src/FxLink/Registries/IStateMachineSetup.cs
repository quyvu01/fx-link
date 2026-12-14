using FxLink.Abstractions.StateMachine;
using Microsoft.Extensions.DependencyInjection;

namespace FxLink.Registries;

public interface IStateMachineSetup
{
    Type StateMachineType { get; }
    IServiceCollection Services { get; }
    void InMemoryRepository();
    void ConnectStateObserver<TStateObserver>() where TStateObserver : IStateObserver;
}
