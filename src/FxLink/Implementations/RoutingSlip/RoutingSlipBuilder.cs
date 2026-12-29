using FxLink.Abstractions.RoutingSlip;
using FxLink.Contexts;
using FxLink.Entities;
using FxLink.Exceptions;

namespace FxLink.Implementations.RoutingSlip;

internal sealed class RoutingSlipBuilder : IRoutingSlipBuilder
{
    internal RoutingSlipMessageWrapped NextStep { get; private set; }
    internal IReadOnlyCollection<ItineraryStep> RemainItinerarySteps { get; private set; }
    internal RoutingSlipSubscription Subscription { get; private set; }
    internal Guid TrackingNumber { get; private set; }
    internal IHeaders Headers => new HeaderBag(_headerBags);
    private readonly List<RoutingSlipMessageWrapped> _itinerarySteps = [];
    private readonly Dictionary<string, object> _headerBags = [];

    public IRoutingSlipBuilder AddActivity<TArguments>(TArguments arguments) where TArguments : class
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var step = new RoutingSlipMessageWrapped<TArguments> { Message = arguments };
        _itinerarySteps.Add(step);
        return this;
    }

    public IRoutingSlipBuilder AddVariable(string key, object value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _headerBags[key] = value;
        return this;
    }

    public IRoutingSlipBuilder SetVariables(IEnumerable<KeyValuePair<string, object>> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        foreach (var variable in variables) AddVariable(variable.Key, variable.Value);
        return this;
    }

    public void AddSubscription(RoutingSlipEventKind events = RoutingSlipEventKind.All) =>
        Subscription = new RoutingSlipSubscription(events);

    public void AddTrackingNumber(Guid trackingNumber) => TrackingNumber = trackingNumber;

    internal void Build()
    {
        if (TrackingNumber == Guid.Empty)
            throw new RoutingSlipException.MissingTrackingNumber();
        if (_itinerarySteps.Count == 0) throw new RoutingSlipException.EmptyItinerary();
        NextStep = _itinerarySteps.First();
        RemainItinerarySteps = [.. _itinerarySteps.Skip(1).Select(x => x.ToItineraryStep())];
    }
}