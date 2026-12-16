using System.Text.Json;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;

namespace FxLink.Implementations.RoutingSlip;

internal sealed class RoutingSlipBuilder : IRoutingSlipBuilder
{
    internal IReadOnlyCollection<ItineraryStep> ItinerarySteps => _itinerarySteps;
    internal RoutingSlipSubscription Subscription { get; private set; }
    internal Guid? TrackingNumber { get; private set; }
    internal IHeaders Headers => new HeaderBag(_headerBags);
    private readonly List<ItineraryStep> _itinerarySteps = [];
    private readonly Dictionary<string, object> _headerBags = [];

    public IRoutingSlipBuilder AddArgument<TArgument>(TArgument arguments)
    {
        var json = JsonSerializer.Serialize(arguments, MessagingConstants.JsonSerializerOptions);
        _itinerarySteps.Add(new ItineraryStep(typeof(TArgument).AssemblyQualifiedName, json));
        return this;
    }

    public IRoutingSlipBuilder SetVariable(string key, object value)
    {
        _headerBags[key] = value;
        return this;
    }

    public void AddSubscription(Uri queue, RoutingSlipEventKind events = RoutingSlipEventKind.All) =>
        Subscription = new RoutingSlipSubscription(queue, events);

    public void AddTrackingNumber(Guid trackingNumber) => TrackingNumber = trackingNumber;

    internal void ValidateItSelf()
    {
        if (TrackingNumber == null)
            throw new ArgumentNullException(nameof(TrackingNumber),
                "Tracking number cannot be null."); // Todo: add to FxLink exceptions
    }
}