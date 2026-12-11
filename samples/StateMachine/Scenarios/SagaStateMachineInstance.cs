using FxLink.Abstractions.StateMachine;

namespace StateMachine.Scenarios;

public class SagaStateMachineInstance : IStateMachineInstance
{
    public Guid CorrelationId { get; set; }
    public string Name { get; set; }
    public string State { get; set; }
}