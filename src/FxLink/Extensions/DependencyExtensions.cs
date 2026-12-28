using System.Diagnostics.CodeAnalysis;
using FxLink.Abstractions;
using FxLink.Implementations;
using FxLink.InternalPipelineBehaviors;
using FxLink.PipelineBehaviors;
using FxLink.Registries;
using FxLink.Registries.Implementations;
using FxLink.Supervision;
using FxLink.Wrappers;
using Microsoft.Extensions.DependencyInjection;

namespace FxLink.Extensions;

public static class DependencyExtensions
{
    public static IDistributedConfigurator AddFxLink(this IServiceCollection services,
        [NotNull] Action<IConfigurator> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var configurator = new Configurator(services);

        // Tracing is outermost on both sides: its span is what the behaviors the caller adds (the outbox, the inbox)
        // and the retry run in, and what a message carries on to the next hop.
        configurator.AddPublisherPipelineBehaviors(c => c
            .Of(typeof(TracingPublisherPipelineBehavior<>))
            .Of(typeof(PublisherErrorPipelineBehavior<>))
        );
        configurator.AddConsumerPipelineBehaviors(c => c
            .Of(typeof(TracingConsumerPipelineBehavior<>))
        );

        options.Invoke(configurator);

        // Registered after the caller's options so it runs inside every behavior they add, the Outbox included:
        // observers then see a message when it is really sent, not when it is only stored in the outbox.
        configurator.AddPublisherPipelineBehaviors(c => c
            .Of(typeof(PublishObserverPipelineBehavior<>))
        );

        services.AddSingleton(configurator.MessageKeys);
        services.AddSingleton<MessageTypeResolver>();
        services.AddSingleton<ServiceInstanceIdentity>();
        services.AddScoped(typeof(IConsumerConnector<>), typeof(ConsumerConnector<>));
        services.AddTransient(typeof(PublisherPipelineBehaviorOrchestrator<>));
        services.AddTransient(typeof(ConsumerPipelineBehaviorOrchestrator<>));
        services.AddSingleton(configurator.SupervisorOptions);
        services.AddSingleton<IBrokerConnectionMonitor, BrokerConnectionMonitor>();
        services.AddSingleton<ITransportHeaderBuilder>(new TransportHeaderBuilder());
        
        services.AddSingleton<InMemoryResponseProcessor>();
        services.AddSingleton<IInMemoryResponseSetter>(sp => sp.GetRequiredService<InMemoryResponseProcessor>());
        services.AddSingleton<IInMemoryResponseGetter>(sp => sp.GetRequiredService<InMemoryResponseProcessor>());
        
        services.AddScoped<IPublisher, Publisher>();
        services.AddSingleton(typeof(IRequester<>), typeof(Requester<>));

        // Transport-agnostic: every transport's reply-queue receive path resolves this generically
        // to deserialize a wire-format response body and complete the matching Requester<> await.
        services.AddSingleton(typeof(IWireResultDispatcher<>), typeof(WireResultDispatcher<>));

        // Scoped, not Singleton: this resolver's captured IServiceProvider must be the ambient
        // per-message scope, not the root container — EnqueueAsync needs to land on the exact same
        // scoped DbContext the consumer's own business write uses (that's the whole point of the
        // Outbox atomicity guarantee). A Singleton resolver would permanently capture the root
        // provider instead, silently breaking that guarantee for any scope-aware IOutboxStore
        // (e.g. an EF Core-backed one — InMemory doesn't care, it has no scoping concerns at all).
        services.AddScoped(typeof(IOutboxStoreResolver<>), typeof(OutboxStoreResolver<>));

        // Scoped for the same reason as IOutboxStoreResolver above — InMemoryInboxStore doesn't care
        // (it's a process-wide Singleton with no scoping concerns), but a future scope-aware
        // IInboxStore backend (e.g. EF Core, sharing the consumer's own scoped DbContext) would.
        services.AddScoped(typeof(IInboxStoreResolver<>), typeof(InboxStoreResolver<>));

        services.AddSingleton(typeof(BatchAccumulatorFactory<,>));

        services.AddSingleton(typeof(IConsumerConfiguratorResolver<>), typeof(ConsumerConfiguratorResolver<>));

        configurator.AddConsumerPipelineBehaviors(c => c
            .Of(typeof(RetryPipelineBehavior<>))
            // Must stay right after Retry (= inside it): absorbs failing request messages so Retry never sees them.
            .Of(typeof(RequestFaultPipelineBehavior<>))
            .Of(typeof(ConsumeObserverPipelineBehavior<>))
        );

        return new DistributedConfigurator(services);
    }
}