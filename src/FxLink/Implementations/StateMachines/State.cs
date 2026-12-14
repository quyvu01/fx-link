using FxLink.Abstractions.StateMachine;

namespace FxLink.Implementations.StateMachines;

internal sealed record State(string Name) : IState
{
    internal static State Of(string name) => new(name);
}