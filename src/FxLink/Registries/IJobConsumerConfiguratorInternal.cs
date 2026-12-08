namespace FxLink.Registries;

internal interface IJobConsumerConfiguratorInternal
{
    Func<IStateMachineSetup> JobStateMachineSetupCallback { get; }
    Func<IStateMachineSetup> JobTypeStateMachineSetupCallback { get; }
    Func<IStateMachineSetup> JobAttemptStateMachineSetupCallback { get; }
}