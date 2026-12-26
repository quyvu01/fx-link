using FxLink.Abstractions.RoutingSlip;
using FxLink.Azure.ServiceBus.Abstractions;
using FxLink.Azure.ServiceBus.Extensions;
using FxLink.Azure.ServiceBus.Topology;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.Azure.ServiceBus.Tests;

// A Uri-addressed routing slip step goes to a topic of its own destination, and only the activity registered for
// that Uri has a subscription on it.
public class ServiceBusRoutingSlipDestinationTests
{
    public sealed class AlphaArgs;

    public sealed class BetaArgs;

    public sealed class AlphaActivity : IExecuteActivity<AlphaArgs>
    {
        public Task<IExecuteResult> ExecuteAsync(IExecuteContext<AlphaArgs> context, CancellationToken token = default) =>
            Task.FromResult(context.Completed());
    }

    public sealed class BetaActivity : IExecuteActivity<BetaArgs>
    {
        public Task<IExecuteResult> ExecuteAsync(IExecuteContext<BetaArgs> context, CancellationToken token = default) =>
            Task.FromResult(context.Completed());
    }

    private static ServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(options =>
        {
            options.AddServiceBus(bus =>
                bus.ConnectionString("Endpoint=sb://localhost;SharedAccessKeyName=k;SharedAccessKey=v"));
            options.AddRoutingSlip(cfg => cfg
                .AddActivity<AlphaActivity>(new Uri("queue:alpha"))
                .AddActivity<BetaActivity>(new Uri("queue:beta"))
                .AddActivity<AlphaActivity>());
        });
        return services.BuildServiceProvider();
    }

    private static TopicModel[] DynamicTopics(ServiceBusTopology topology) =>
        [.. topology.Topics.Where(t => t.MessageType == typeof(RoutingSlipMessageWrapped<DynamicRoutingMessage>))];

    [Fact]
    public void Each_destination_has_a_topic_of_its_own_with_only_its_activity_subscribed()
    {
        using var provider = Build();

        var topics = DynamicTopics(provider.GetRequiredService<ServiceBusTopologyBuilder>().Build());

        topics.Length.ShouldBe(2);
        var alpha = topics.Single(t => t.Name.EndsWith(".queue-alpha"));
        var beta = topics.Single(t => t.Name.EndsWith(".queue-beta"));
        alpha.Subscriptions.Single().ConsumerType.ShouldBe(typeof(AlphaActivity));
        beta.Subscriptions.Single().ConsumerType.ShouldBe(typeof(BetaActivity));
    }

    [Fact]
    public void There_is_no_shared_topic_for_addressed_messages()
    {
        using var provider = Build();
        var builder = provider.GetRequiredService<ServiceBusTopologyBuilder>();

        var shared = builder.ResolveTopicName(typeof(RoutingSlipMessageWrapped<DynamicRoutingMessage>));

        DynamicTopics(builder.Build()).ShouldAllBe(t => t.Name != shared);
    }

    [Fact]
    public void A_topic_name_is_the_message_topic_plus_the_normalized_destination()
    {
        using var provider = Build();
        var builder = provider.GetRequiredService<ServiceBusTopologyBuilder>();

        builder.ResolveTopicName(typeof(RoutingSlipMessageWrapped<DynamicRoutingMessage>), "queue-alpha")
            .ShouldBe(builder.ResolveTopicName(typeof(RoutingSlipMessageWrapped<DynamicRoutingMessage>)) + ".queue-alpha");
    }

    [Fact]
    public async Task The_topic_the_client_publishes_to_is_the_topic_the_topology_declares()
    {
        await using var provider = Build();
        var client = provider.GetRequiredService<IServiceBusMessagingClient>();

        var published = client.GetTopicName(typeof(RoutingSlipMessageWrapped<DynamicRoutingMessage>), "queue-alpha");

        DynamicTopics(provider.GetRequiredService<ServiceBusTopologyBuilder>().Build()).Select(t => t.Name)
            .ShouldContain(published);
    }
}
