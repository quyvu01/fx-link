using System.Text.Json;
using Azure.Messaging.ServiceBus.Administration;
using FxLink.Azure.ServiceBus.Topology;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.ServiceBus;

namespace FxLink.IntegrationTests.Support;

// The Azure Service Bus emulator the Service Bus tests talk to: one container (with the SQL Server it needs) for the
// whole run, started by the first test that needs it and removed when the process ends.
//
// The emulator keeps nothing between restarts and holds one namespace, so tests share it and keep apart by the names
// of what they declare.
//
// The emulator serves its administration API on a port of its own, and FxLink builds both of its clients from one
// connection string, so FxLink cannot create the topics and subscriptions itself here (AutoProvision is off in these
// tests). ProvisionAsync creates them from the topology FxLink exports for the emulator (IServiceBusTopologyExporter),
// which also tests that export. What can only be created while running (a subscription per instance) is not covered.
// The Azure.Messaging.ServiceBus of this project is newer than the one the library asks for, because the older one
// cannot reach the emulator's administration API.
//
// To use an emulator (or a namespace) that is already running set FXLINK_SERVICEBUS_CONNECTION to its connection string;
// no container is started then. A server that cannot be reached fails the test: it never counts as a pass.
public static class ServiceBusBroker
{
    private const string DefaultImage = "mcr.microsoft.com/azure-messaging/servicebus-emulator:latest";

    private static readonly Lazy<Task<(string Amqp, string Administration)>> Started = new(StartAsync);

    /// <summary>The connection string to send and receive with (AMQP).</summary>
    public static string ConnectionString => Result().Amqp;

    /// <summary>
    /// The connection string to create and delete entities with. The emulator serves that on a port of its own (5300
    /// inside the container), which is not the one of ConnectionString.
    /// </summary>
    public static string AdministrationConnectionString => Result().Administration;

    private static (string Amqp, string Administration) Result() => Started.Value.IsCompletedSuccessfully
        ? Started.Value.Result
        : throw new InvalidOperationException("Call ServiceBusBroker.EnsureAsync() before using the emulator.");

    public static async Task EnsureAsync() => await Started.Value;

    private static async Task<(string Amqp, string Administration)> StartAsync()
    {
        if (Environment.GetEnvironmentVariable("FXLINK_SERVICEBUS_CONNECTION") is { Length: > 0 } connection)
            return (connection, Environment.GetEnvironmentVariable("FXLINK_SERVICEBUS_ADMIN_CONNECTION") ?? connection);

        var image = Environment.GetEnvironmentVariable("FXLINK_SERVICEBUS_IMAGE") is { Length: > 0 } custom
            ? custom
            : DefaultImage;
        var container = new ServiceBusBuilder(image).WithAcceptLicenseAgreement(true).Build();
        ProcessLifetime.Dispose(container);
        await container.StartAsync();
        var amqp = container.GetConnectionString();
        var http = container.GetMappedPublicPort(ServiceBusBuilder.ServiceBusHttpPort);
        var amqpPort = container.GetMappedPublicPort(ServiceBusBuilder.ServiceBusPort);
        return (amqp, amqp.Replace($":{amqpPort}", $":{http}"));
    }

    /// <summary>
    /// Creates what the consumers registered in the provider listen on, from the topology FxLink exports for the
    /// emulator. Safe to call again: what exists is left as it is.
    /// </summary>
    public static async Task ProvisionAsync(IServiceProvider provider)
    {
        await EnsureAsync();
        var json = provider.GetRequiredService<IServiceBusTopologyExporter>().ToEmulatorConfigJson();
        var admin = new ServiceBusAdministrationClient(AdministrationConnectionString);
        var ns = JsonDocument.Parse(json).RootElement.GetProperty("UserConfig").GetProperty("Namespaces")[0];

        foreach (var queue in ns.GetProperty("Queues").EnumerateArray())
        {
            var name = queue.GetProperty("Name").GetString()!;
            if (await admin.QueueExistsAsync(name)) continue;
            var properties = queue.GetProperty("Properties");
            await admin.CreateQueueAsync(new CreateQueueOptions(name)
            {
                RequiresSession = properties.GetProperty("RequiresSession").GetBoolean(),
                MaxDeliveryCount = properties.GetProperty("MaxDeliveryCount").GetInt32(),
                LockDuration = System.Xml.XmlConvert.ToTimeSpan(properties.GetProperty("LockDuration").GetString()!)
            });
        }

        foreach (var topic in ns.GetProperty("Topics").EnumerateArray())
        {
            var topicName = topic.GetProperty("Name").GetString()!;
            if (!await admin.TopicExistsAsync(topicName)) await admin.CreateTopicAsync(topicName);

            foreach (var subscription in topic.GetProperty("Subscriptions").EnumerateArray())
            {
                var name = subscription.GetProperty("Name").GetString()!;
                var properties = subscription.GetProperty("Properties");
                var lockDuration =
                    System.Xml.XmlConvert.ToTimeSpan(properties.GetProperty("LockDuration").GetString()!);
                if (await admin.SubscriptionExistsAsync(topicName, name))
                {
                    // A test before this one may have used other settings for the same subscription.
                    var existing = (await admin.GetSubscriptionAsync(topicName, name)).Value;
                    existing.MaxDeliveryCount = properties.GetProperty("MaxDeliveryCount").GetInt32();
                    existing.LockDuration = lockDuration;
                    await admin.UpdateSubscriptionAsync(existing);
                    continue;
                }

                var rule = subscription.GetProperty("Rules")[0];
                await admin.CreateSubscriptionAsync(new CreateSubscriptionOptions(topicName, name)
                    {
                        MaxDeliveryCount = properties.GetProperty("MaxDeliveryCount").GetInt32(),
                        LockDuration = lockDuration,
                        DeadLetteringOnMessageExpiration = true
                    },
                    new CreateRuleOptions(rule.GetProperty("Name").GetString()!,
                        new SqlRuleFilter(rule.GetProperty("Properties").GetProperty("SqlFilter")
                            .GetProperty("SqlExpression").GetString()!)));
            }
        }
    }
}
