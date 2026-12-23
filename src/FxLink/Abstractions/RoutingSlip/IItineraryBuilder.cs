namespace FxLink.Abstractions.RoutingSlip;

public interface IItineraryBuilder
{
    IItineraryBuilder AddActivity<TArguments>(TArguments arguments);
    IItineraryBuilder AddActivitiesFromSourceItinerary();
    IItineraryBuilder AddVariable(string key, object value);
}