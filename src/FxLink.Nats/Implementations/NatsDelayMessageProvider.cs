using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Nats.Abstractions;
using FxLink.Statics;

namespace FxLink.Nats.Implementations;

/// <summary>
/// Default IDelayMessageProvider for FxLink.Nats, backed by NATS message scheduling (server 2.12+).
/// Registered via IConfigurator.UseNatsDelayScheduler().
/// </summary>
internal sealed class NatsDelayMessageProvider(INatsMessagingClient client, IServiceProvider serviceProvider)
    : IDelayMessageProvider
{
    public Task PublishDelayedAsync<TMessage>(TMessage message, IContext context, long delayInMs,
        CancellationToken cancellationToken = default) where TMessage : class
    {
        var envelope = new Envelope<TMessage>(message, context);
        var serializedMessage = JsonSerializer.Serialize(envelope, MessagingConstants.JsonSerializerOptions);
        return client.PublishScheduledAsync(client.GetSubject(typeof(TMessage), DestinationName.Of(message)), serializedMessage,
            typeof(TMessage).AssemblyQualifiedName, TimeSpan.FromMilliseconds(delayInMs),
            serviceProvider.GetService<ITransportHeaderBuilder>()?.Build(context), cancellationToken);
    }
}
