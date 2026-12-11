using System.Reflection;
using FxLink.Abstractions;
using FxLink.Abstractions.JobService;
using FxLink.BackgroundServices;
using FxLink.Extensions;
using FxLink.Implementations;
using FxLink.Implementations.JobService;
using FxLink.Implementations.JobService.JobStateMachines.Events;
using FxLink.InMemory;
using FxLink.InternalPipelineBehaviors;
using FxLink.Supervision;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FxLink.Registries.Implementations;

internal class Configurator(IServiceCollection services) : IConfigurator
{
    public IServiceCollection Services { get; } = services;
    public IMessageKeys MessageKeys { get; } = new MessageKeys();
    internal ISupervisorOptions SupervisorOptions { get; private set; } = new SupervisorOptions();
    internal IOutboxRegistry OutboxRegistry { get; } = new OutboxRegistry();
    internal IInboxRegistry InboxRegistry { get; } = new InboxRegistry();

    public void AddConsumer<TConsumer>() where TConsumer : IConsumer => AddConsumer(typeof(TConsumer));

    public void AddConsumerDefinition<TConsumerDefinition>() where TConsumerDefinition : IConsumerDefinition
        => AddConsumerTypeDefinition(typeof(TConsumerDefinition));

    public void AddMessageDefinition<TMessageDefinition>() where TMessageDefinition : IMessageDefinition
        => AddMessageTypeDefinition(typeof(TMessageDefinition));

    public void AddConsumersFromAssemblies(Assembly assembly)
    {
        var consumerTypes = assembly.DefinedTypes
            .Where(type => typeof(IConsumer).IsAssignableFrom(type) && type.IsClosedConcreteType());
        foreach (var consumerType in consumerTypes) AddConsumer(consumerType);
    }

    // Not use in production
    public void UseInMemory()
    {
        Services.TryAddSingleton(typeof(IInMemoryMessageProcessor<>), typeof(InMemoryInMemoryMessage<>));
        Services.AddSingleton<InMemoryMessageUnPublisherDispatcher>();
        Services.TryAddSingleton(typeof(IClientConnector<>), typeof(InMemoryClientConnector<>));
        Services.AddSingleton<InMemoryResponseProcessor>();
    }

    public void UseOutbox(Action<IOutboxConfigurator> option)
    {
        ArgumentNullException.ThrowIfNull(option);
        var outboxConfig = new OutboxConfigurator(Services, OutboxRegistry);
        option.Invoke(outboxConfig);

        this.AddPublisherPipelineBehaviors(c => c
            .Of(typeof(OutboxPublisherPipelineBehavior<>))
        );

        // TryAdd: only takes effect if the callback above never called DispatcherOptions(...) —
        // OutboxDispatcherWorker/OutboxCleanupWorker require IOutboxDispatcherOptions unconditionally,
        // so it must resolve to sensible defaults even when the caller never touches it.
        Services.TryAddSingleton<IOutboxDispatcherOptions, OutboxDispatcherOptions>();

        Services.AddSingleton(OutboxRegistry);
        Services.AddSingleton(typeof(OutboxTypedRowSender<>));
        Services.AddSingleton<OutboxRowSender>();
        Services.AddHostedService<OutboxDispatcherWorker>();
        Services.AddHostedService<OutboxCleanupWorker>();
    }

    public void UseInbox(Action<IInboxConfigurator> option)
    {
        ArgumentNullException.ThrowIfNull(option);
        var inboxConfig = new InboxConfigurator(Services, InboxRegistry);
        option.Invoke(inboxConfig);

        this.AddConsumerPipelineBehaviors(c => c
            .Of(typeof(InboxPipelineBehavior<>))
        );

        // TryAdd: only takes effect if the callback above never called Options(...) — InboxCleanupWorker
        // needs IInboxOptions unconditionally the same way OutboxDispatcherWorker/OutboxCleanupWorker
        // need IOutboxDispatcherOptions, so it must resolve to sensible (already-valid) defaults even
        // when the caller never touches it — see InboxOptions' own property initializers.
        Services.TryAddSingleton<IInboxOptions, InboxOptions>();

        Services.AddSingleton(InboxRegistry);
        Services.AddHostedService<InboxCleanupWorker>();
    }

    public void ConfigureSupervisor(Action<ISupervisorOptions> options)
    {
        var supervisorOptions = new SupervisorOptions();
        options?.Invoke(supervisorOptions);
        SupervisorOptions = supervisorOptions;
    }

    public void AddConsumer(Type consumerType)
    {
        consumerType.GetInterfaces()
            .Where(a => a.IsGenericType)
            .ForEach(serviceType =>
            {
                var serviceTypeDefinition = serviceType.GetGenericTypeDefinition();
                if (serviceTypeDefinition != typeof(IConsumer<>) &&
                    serviceTypeDefinition != typeof(IJobConsumer<>)) return;
                var messageType = serviceType.GetGenericArguments()[0];

                if (serviceTypeDefinition == typeof(IJobConsumer<>))
                {
                    Services.TryAddEnumerable(new ServiceDescriptor(serviceType: serviceType, serviceKey: consumerType,
                        implementationType: consumerType, ServiceLifetime.Scoped));
                    var requestMessage = typeof(IJobSubmit<>).MakeGenericType(messageType);
                    var jobServiceType = typeof(IConsumer<>).MakeGenericType(requestMessage);
                    var implementationType = typeof(JobSubmittedConsumer<>).MakeGenericType(messageType);
                    Services.TryAddEnumerable(new ServiceDescriptor(serviceType: jobServiceType, serviceKey: jobServiceType,
                        implementationType: implementationType, ServiceLifetime.Scoped));
                    MessageKeys.AddMessageKey(requestMessage, jobServiceType);
                    AddJobRuntime(consumerType, messageType);
                    return;
                }


                Services.TryAddEnumerable(new ServiceDescriptor(serviceType: serviceType, serviceKey: consumerType,
                    implementationType: consumerType, ServiceLifetime.Scoped));

                if (TryUnwrapBatchMessageType(messageType, out var wireMessageType))
                {
                    MessageKeys.AddMessageKey(wireMessageType, consumerType);

                    Services.AddKeyedSingleton(typeof(IBatchAccumulator<>).MakeGenericType(wireMessageType),
                        consumerType, (sp, _) =>
                        {
                            var batchAccumulatorFactoryService = (IBatchAccumulatorFactory)sp
                                .GetRequiredService(typeof(BatchAccumulatorFactory<,>)
                                    .MakeGenericType(consumerType, wireMessageType));
                            return batchAccumulatorFactoryService.CreateBatchAccumulator();
                        });

                    var batchPipelineServiceType = typeof(IConsumerPipelineBehavior<>)
                        .MakeGenericType(typeof(IBatch<>).MakeGenericType(wireMessageType));

                    var batchRetryImplType = typeof(BatchRetryPipelineBehavior<>).MakeGenericType(wireMessageType);

                    Services.TryAddEnumerable(
                        new ServiceDescriptor(batchPipelineServiceType, batchRetryImplType, ServiceLifetime.Scoped));
                    return;
                }

                MessageKeys.AddMessageKey(messageType, consumerType);
            });
    }

    // Everything an instance needs to actually run the jobs of this consumer.
    private void AddJobRuntime(Type consumerType, Type jobType)
    {
        Services.TryAddSingleton<JobRunner>();
        Services.AddHostedService<JobHeartbeatService>();
        Services.AddSingleton(new JobTypeRegistration(JobTypeIds.Of(jobType)));

        var startJobConsumer = typeof(StartJobConsumer<,>).MakeGenericType(consumerType, jobType);
        AddRuntimeConsumer(typeof(IStartJob), startJobConsumer);
        AddRuntimeConsumer(typeof(ICheckJobAttemptStatus), typeof(CheckJobAttemptStatusConsumer));
        AddRuntimeConsumer(typeof(ICancelRunningJob), typeof(CancelRunningJobConsumer));

        var finalizeJobConsumer = typeof(FinalizeJobConsumer<>).MakeGenericType(jobType);
        AddRuntimeConsumer(typeof(ICompleteJob), finalizeJobConsumer);
        AddRuntimeConsumer(typeof(IFaultJob), finalizeJobConsumer);
    }

    private void AddRuntimeConsumer(Type messageType, Type consumerType)
    {
        ArgumentNullException.ThrowIfNull(messageType);
        ArgumentNullException.ThrowIfNull(consumerType);
        if (typeof(IInstanceConsumer).IsAssignableFrom(consumerType))
            AddConsumerTypeDefinition(typeof(InstanceConsumerDefinition<>).MakeGenericType(consumerType));

        Services.TryAddEnumerable(new ServiceDescriptor(serviceType: typeof(IConsumer<>).MakeGenericType(messageType),
            serviceKey: consumerType, implementationType: consumerType, ServiceLifetime.Scoped));
        MessageKeys.AddMessageKey(messageType, consumerType);
    }

    private static bool TryUnwrapBatchMessageType(Type messageType, out Type innerType)
    {
        if (messageType.IsGenericType && messageType.GetGenericTypeDefinition() == typeof(IBatch<>))
        {
            innerType = messageType.GetGenericArguments().First();
            return true;
        }

        innerType = null;
        return false;
    }

    internal void AddConsumerTypeDefinition(Type consumerDefinition)
    {
        if (consumerDefinition.GetGenericBaseType(typeof(ConsumerDefinition<>)) is not { } configForConsumer) return;
        var serviceType = typeof(IConsumerDefinition<>)
            .MakeGenericType(configForConsumer.GetGenericArguments());
        Services.TryAddEnumerable(new ServiceDescriptor(serviceType, consumerDefinition,
            ServiceLifetime.Singleton));
    }

    internal void AddMessageTypeDefinition(Type messageDefinition)
    {
        if (messageDefinition.GetGenericBaseType(typeof(MessageDefinition<>)) is not { } configForMessage) return;
        var serviceType = typeof(IMessageDefinition<>).MakeGenericType(configForMessage.GetGenericArguments());
        Services.TryAddEnumerable(new ServiceDescriptor(serviceType, messageDefinition,
            ServiceLifetime.Singleton));
    }
}