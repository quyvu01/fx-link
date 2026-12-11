namespace StateMachine.Scenarios.Events;

public interface IGetName
{
    string Name { get; }
}

public interface INameResponse
{
    string Name { get; }
}