namespace FxLink.Abstractions.RoutingSlip;

/// <summary>
/// Builds the steps a routing slip goes on with after an activity revises its itinerary
/// (<see cref="Contexts.IExecuteContext{TArgument}.ReviseItinerary"/>). It starts empty: the steps the slip had left
/// are kept only where <see cref="AddActivitiesFromSourceItinerary"/> is called, and every one not put back is dropped.
/// A revised itinerary with no steps ends the slip.
/// </summary>
public interface IItineraryBuilder
{
    /// <summary>Adds a step to run, after the steps added before it.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="arguments"/> is null.</exception>
    IItineraryBuilder AddActivity<TArguments>(TArguments arguments);

    /// <summary>
    /// Puts the steps the slip had left here, in their order. Without it they are dropped. Calling it again does nothing:
    /// they can only be put back once.
    /// </summary>
    IItineraryBuilder AddActivitiesFromSourceItinerary();

    /// <summary>Sets a variable of the slip, replacing one of the same key.</summary>
    /// <exception cref="ArgumentException"><paramref name="key"/> is null or blank.</exception>
    IItineraryBuilder AddVariable(string key, object value);

    /// <summary>
    /// Sets several variables of the slip at once, each as <see cref="AddVariable"/> does: one of the same key is
    /// replaced, the others are kept. An empty list changes nothing.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="variables"/> is null.</exception>
    /// <exception cref="ArgumentException">The key of a variable is null or blank; the ones before it were set.</exception>
    IItineraryBuilder SetVariables(IEnumerable<KeyValuePair<string, object>> variables);
}