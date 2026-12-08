using System.Diagnostics.CodeAnalysis;
using FxLink.Abstractions.StateMachine;
using FxLink.EntityFramework.Registries;
using FxLink.EntityFramework.Repositories;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;

namespace FxLink.EntityFramework.Extensions;

public static class DependencyExtensions
{
    public static void EntityFrameworkRepository(this IStateMachineSetup stateMachineSetup,
        [NotNull] Action<IStateMachineEntityFrameworkConfigurator> options)
    {
        ArgumentNullException.ThrowIfNull(stateMachineSetup);
        ArgumentNullException.ThrowIfNull(options);
        var services = stateMachineSetup.Services;
        var configurator = new StateMachineEntityFrameworkConfigurator(stateMachineSetup, services);
        options.Invoke(configurator);
        configurator.ValidateItSelf();
        services.AddScoped(typeof(IStateMachineInstanceRepository<>), typeof(StateMachineInstanceRepository<>));
        stateMachineSetup.Services.AddKeyedSingleton<StateMachineEntityFrameworkOptions>(
            configurator.StateMachineInstanceType, configurator.ToOptions());
    }

    public static void EntityFrameworkRepository(this IJobConsumerConfigurator jobConsumerConfigurator,
        [NotNull] Action<IStateMachineEntityFrameworkConfigurator> options)
    {
        ArgumentNullException.ThrowIfNull(jobConsumerConfigurator);
        ArgumentNullException.ThrowIfNull(options);
        if (jobConsumerConfigurator is not IJobConsumerConfiguratorInternal internalConfig) return;
        var jobStateMachineSetup = internalConfig.JobStateMachineSetupCallback.Invoke();
        jobStateMachineSetup.EntityFrameworkRepository(options);
        var jobTypeStateMachineSetup = internalConfig.JobTypeStateMachineSetupCallback.Invoke();
        jobTypeStateMachineSetup.EntityFrameworkRepository(options);
        var jobAttemptStateMachineSetup = internalConfig.JobAttemptStateMachineSetupCallback.Invoke();
        jobAttemptStateMachineSetup.EntityFrameworkRepository(options);
    }
}