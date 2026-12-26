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

    // One topic per message type. A message addressed to a destination (a DynamicRoutingMessage, a RoutingSlipEvent) has
    // one per destination instead of a shared one: a consumer subscribes to the topic of its own destination only (see
    // ConsumerDestinations), so it is not handed everything addressed elsewhere.
    private IEnumerable<TopicModel> BuildTopics(Type messageType, IReadOnlyList<Type> consumerTypes, bool perInstance) =>
        consumerTypes
            .GroupBy(c => ConsumerDestinations.Of(serviceProvider, c, messageType))
            // An activity with no Uri has nothing to read of the addressed steps.
            .Where(g => g.Key is not null || !ConsumerDestinations.IsAddressedStep(messageType))
            .Select(g => new TopicModel(ResolveTopicName(messageType, g.Key), messageType,
                g.Select(c => BuildSubscription(c, perInstance)).ToArray()));

    private SubscriptionModel BuildSubscription(Type consumerType, bool perInstance)
    {
        var name = ResolveSubscriptionName(consumerType);
        var endpoint = ResolveEndpoint(consumerType);
        if (!perInstance || !typeof(IInstanceConsumer).IsAssignableFrom(consumerType))
            return new SubscriptionModel(name, consumerType, AutoDeleteOnIdle: EndpointName.IdleTimeoutOf(endpoint));

        // Temporary: the next start has a new id, so nothing could ever read this one again.
        var instanceId = serviceProvider.GetRequiredService<ServiceInstanceIdentity>().Id;
        return new SubscriptionModel(ServiceBusNamingExtensions.SanitizeSubscription($"{name}.{instanceId:N}"),
            consumerType, PerInstance: true,
            EndpointName.IdleTimeoutOf(endpoint) ?? IInstanceConsumer.EndpointIdleTimeout);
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

    // Service Bus does not delete a subscription idle for less than this.
    private static readonly TimeSpan MinimumAutoDeleteOnIdle = TimeSpan.FromMinutes(5);

    private IConsumerEndpointConfigurator ResolveEndpoint(Type consumerType)
    {
        var endpoint = ((IConsumerConfiguratorResolver)serviceProvider
            .GetRequiredService(typeof(IConsumerConfiguratorResolver<>).MakeGenericType(consumerType)))
            .Resolve<IConsumerEndpointConfigurator>();
        if (endpoint is { IsAutoDelete: true, DeleteOnIdleTime: { } idle } && idle < MinimumAutoDeleteOnIdle)
            throw new ArgumentOutOfRangeException(nameof(IConsumerEndpointConfigurator.DeleteOnIdleTime), idle,
                $"{consumerType.Name}: Azure Service Bus deletes an idle subscription after {MinimumAutoDeleteOnIdle} " +
                "at the earliest, so AutoDeleteOnIdle cannot be shorter.");
        return endpoint;
    }

    // A consumer can override its subscription name via IConsumerConfigurator<TConsumer>.ReceiveEndpoint(...).
    public string ResolveSubscriptionName(Type consumerType) =>
        ResolveEndpoint(consumerType) is { } endpoint
            ? ServiceBusNamingExtensions.SanitizeSubscription(EndpointName.Of(endpoint.Endpoint))
            : consumerType.GetSubscriptionName();
}
