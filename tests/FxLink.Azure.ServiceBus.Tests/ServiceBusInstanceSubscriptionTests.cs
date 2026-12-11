using FxLink.Abstractions.JobService;
using FxLink.Azure.ServiceBus.Extensions;
using FxLink.Azure.ServiceBus.Topology;
using FxLink.Contexts;
using FxLink.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FxLink.Azure.ServiceBus.Tests;

// A job consumer brings consumers whose messages name one instance (start, status check, cancel).
public class ServiceBusInstanceSubscriptionTests
{
    public sealed class Resize;

    public sealed class ResizeJobConsumer : IJobConsumer<Resize>
    {
        public Task RunAsync(IJobConsumeContext<Resize> context) => Task.CompletedTask;
    }

    private static ServiceProvider Build(bool autoProvision)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFxLink(options =>
        {
            options.AddConsumer<ResizeJobConsumer>();
            options.AddServiceBus(bus =>
            {
                bus.ConnectionString("Endpoint=sb://localhost;SharedAccessKeyName=k;SharedAccessKey=v");
                bus.AutoProvision(autoProvision);
            });
        });
        return services.BuildServiceProvider();
    }

    private static SubscriptionModel[] StartJobSubscriptions(ServiceBusTopology topology) => topology.Topics
        .Single(topic => topic.MessageType.Name == "IStartJob").Subscriptions.ToArray();

    [Fact]
    public void Each_instance_gets_its_own_subscription_for_instance_messages()
    {
        using var first = Build(autoProvision: true);
        using var second = Build(autoProvision: true);

        var a = StartJobSubscriptions(first.GetRequiredService<ServiceBusTopologyBuilder>().Build()).Single();
        var b = StartJobSubscriptions(second.GetRequiredService<ServiceBusTopologyBuilder>().Build()).Single();

        a.PerInstance.ShouldBeTrue();
        a.Name.ShouldNotBe(b.Name);
        a.Name.Length.ShouldBeLessThanOrEqualTo(50);
        // Stable for the life of the instance: a restart of the connector must find the same subscription.
        StartJobSubscriptions(first.GetRequiredService<ServiceBusTopologyBuilder>().Build()).Single().Name
            .ShouldBe(a.Name);
    }

    [Fact]
    public void Without_AutoProvision_the_subscription_stays_shared()
    {
        using var first = Build(autoProvision: false);
        using var second = Build(autoProvision: false);

        var a = StartJobSubscriptions(first.GetRequiredService<ServiceBusTopologyBuilder>().Build()).Single();
        var b = StartJobSubscriptions(second.GetRequiredService<ServiceBusTopologyBuilder>().Build()).Single();

        a.PerInstance.ShouldBeFalse();
        a.Name.ShouldBe(b.Name);
    }

    [Fact]
    public void The_emulator_export_declares_only_the_shared_subscriptions()
    {
        using var provider = Build(autoProvision: true);

        var first = provider.GetRequiredService<IServiceBusTopologyExporter>().ToEmulatorConfigJson();
        using var other = Build(autoProvision: true);
        var second = other.GetRequiredService<IServiceBusTopologyExporter>().ToEmulatorConfigJson();

        first.ShouldBe(second);
    }
}
