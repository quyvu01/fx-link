using FxLink.Abstractions;
using FxLink.Azure.ServiceBus.Extensions;
using FxLink.Azure.ServiceBus.Registries;
using FxLink.Entities;
using FxLink.Implementations;
using FxLink.Registries;
using FxLink.Statics;
using Microsoft.Extensions.DependencyInjection;

namespace FxLink.Azure.ServiceBus.Topology;

internal sealed class ServiceBusTopologyBuilder(
    IMessageKeys messageKeys,
    IServiceProvider serviceProvider,
    IServiceBusConfiguration configuration)
{
    // perInstance: false describes only what can be declared ahead of time (the emulator export).
    public ServiceBusTopology Build(bool perInstance = true)
    {
        // A subscription named after this instance can only be created while running.
        perInstance &= configuration.AutoProvision;

        var messageKeyMap = messageKeys.GetMessageKeys(); // messageType -> consumerTypes[]
        var topics = messageKeyMap.SelectMany(kv => BuildTopics(kv.Key, kv.Value, perInstance)).ToArray();
        return new ServiceBusTopology(topics, configuration.ReplyQueueName);
    }

    // One topic per message type. A Uri-addressed message (DynamicRoutingMessage) has one per destination instead
    // of a shared one: the activity registered for a Uri subscribes to its own destination's topic only, so it is
    // not handed every other activity's steps.
    private IEnumerable<TopicModel> BuildTopics(Type messageType, IReadOnlyList<Type> consumerTypes, bool perInstance)
    {
        if (messageType != typeof(DynamicRoutingMessage))
            return
            [
                new TopicModel(ResolveTopicName(messageType), messageType,
                    consumerTypes.Select(c => BuildSubscription(c, perInstance)).ToArray())
            ];

        var registry = serviceProvider.GetService<IDynamicActivityRegistry>();
        return consumerTypes
            .Select(c => (Consumer: c, Destination: registry?.GetDestination(c)))
            .Where(x => x.Destination is not null)
            .GroupBy(x => DestinationName.Normalize(x.Destination), x => x.Consumer)
            .Select(g => new TopicModel(ResolveTopicName(messageType, g.Key), messageType,
                g.Select(c => BuildSubscription(c, perInstance)).ToArray()));
    }

    private SubscriptionModel BuildSubscription(Type consumerType, bool perInstance)
    {
        var name = ResolveSubscriptionName(consumerType);
        if (!perInstance || !typeof(IInstanceConsumer).IsAssignableFrom(consumerType))
            return new SubscriptionModel(name, consumerType);

        var instanceId = serviceProvider.GetRequiredService<ServiceInstanceIdentity>().Id;
        return new SubscriptionModel(ServiceBusNamingExtensions.SanitizeSubscription($"{name}.{instanceId:N}"),
            consumerType, PerInstance: true);
    }

    // A message type can override its topic via IMessageDefinition<TMessage>'s MessageConfigurator.Name(...); a
    // definition registered without a name (e.g. one that only calls UseRawJsonSerializer()) falls back to the
    // type-based default.
    //
    // destination (already normalized, see DestinationName) is set for a message addressed to one destination.
    public string ResolveTopicName(Type messageType, string destination = null)
    {
        var messageDefinition = serviceProvider.GetService(typeof(IMessageDefinition<>)
            .MakeGenericType(messageType)) as IMessageDefinition;
        var customName = messageDefinition?.MessageConfigurator.GetName();
        var name = customName is { Length: > 0 }
            ? ServiceBusNamingExtensions.SanitizeTopic(customName)
            : messageType.GetTopicName();
        return destination is null ? name : ServiceBusNamingExtensions.SanitizeTopic($"{name}.{destination}");
    }

    // A consumer can override its subscription name via IConsumerConfigurator<TConsumer>.ReceiveEndpoint(...).
    public string ResolveSubscriptionName(Type consumerType)
    {
        var consumerConfiguration = serviceProvider
                .GetRequiredService(typeof(IConsumerConfiguratorResolver<>).MakeGenericType(consumerType)) as
            IConsumerConfiguratorResolver;
        var customName = consumerConfiguration!.Resolve<IServiceBusReceiveEndpointDefinition>()?.ReceiveEndpoint;
        return customName is { Length: > 0 }
            ? ServiceBusNamingExtensions.SanitizeSubscription(customName)
            : consumerType.GetSubscriptionName();
    }
}
