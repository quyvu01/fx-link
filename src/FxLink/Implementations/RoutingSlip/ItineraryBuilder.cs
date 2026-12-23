using System.Text.Json;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Configurators;
using FxLink.Contexts;
using FxLink.Entities;

namespace FxLink.Implementations.RoutingSlip;

internal sealed class ItineraryBuilder : IItineraryBuilder
{
    internal IReadOnlyCollection<IItineraryStep> ItinerarySteps => _itinerarySteps;
    internal IHeaders Variables => new HeaderBag(_variables);
    private readonly List<IItineraryStep> _itinerarySteps = [];
    private readonly Dictionary<string, object> _variables = [];

    public IItineraryBuilder AddActivity<TArguments>(TArguments arguments)
    {
        var json = JsonSerializer.Serialize(arguments, MessagingConstants.JsonSerializerOptions);
        _itinerarySteps.Add(new ItineraryStep(typeof(TArguments).AssemblyQualifiedName, json));
        return this;
    }

    public IItineraryBuilder AddActivitiesFromSourceItinerary()
    {
        _itinerarySteps.Add(new RevisedItinerarySteps());
        return this;
    }

    public IItineraryBuilder AddVariable(string key, object value)
    {
        _variables[key] = value;
        return this;
    }
}