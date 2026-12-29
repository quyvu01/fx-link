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
    private bool _sourceAdded;
    private readonly Dictionary<string, object> _variables = [];

    public IItineraryBuilder AddActivity<TArguments>(TArguments arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var json = JsonSerializer.Serialize(arguments, MessagingConstants.JsonSerializerOptions);
        _itinerarySteps.Add(new ItineraryStep(typeof(TArguments).AssemblyQualifiedName, json));
        return this;
    }

    public IItineraryBuilder AddActivitiesFromSourceItinerary()
    {
        if (_sourceAdded) return this;
        _sourceAdded = true;
        _itinerarySteps.Add(new RevisedItinerarySteps());
        return this;
    }

    public IItineraryBuilder AddVariable(string key, object value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _variables[key] = value;
        return this;
    }

    public IItineraryBuilder SetVariables(IEnumerable<KeyValuePair<string, object>> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        foreach (var kvp in variables) AddVariable(kvp.Key, kvp.Value);
        return this;
    }
}