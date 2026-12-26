using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Contexts;

namespace FxLink.Entities;

public class RoutingSlipMessageWrapped
{
    public IReadOnlyCollection<ActivityLogEntry> ActivityLogs { get; set; }
    public IReadOnlyCollection<ItineraryStep> RemainingItineraries { get; set; }
    public IHeaders Variables { get; set; }
    internal virtual ItineraryStep ToItineraryStep() => null;
}

public class RoutingSlipMessageWrapped<TMessage> : RoutingSlipMessageWrapped, IDestinationMessage
    where TMessage : class
{
    public TMessage Message { get; set; }

    // A step addressed to a Uri keeps its destination once wrapped, so the transports route it on the exchange,
    // subject or topic of that destination and not on a shared one.
    string IDestinationMessage.Destination => (Message as IDestinationMessage)?.Destination;

    internal override ItineraryStep ToItineraryStep() =>
        new(typeof(TMessage).AssemblyQualifiedName,
            JsonSerializer.Serialize(Message, MessagingConstants.JsonSerializerOptions));
}