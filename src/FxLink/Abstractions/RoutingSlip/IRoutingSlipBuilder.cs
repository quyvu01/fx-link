using FxLink.Entities;

namespace FxLink.Abstractions.RoutingSlip;

public interface IRoutingSlipBuilder
{
    IRoutingSlipBuilder AddActivity<TArguments>(TArguments arguments) where TArguments : class;
    IRoutingSlipBuilder AddVariable(string key, object value);

    /// <summary>
    /// Sets several variables of the slip at once, each as <see cref="AddVariable"/> does: one of the same key is
    /// replaced, the others are kept.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="variables"/> is null.</exception>
    /// <exception cref="ArgumentException">The key of a variable is null or blank; the ones before it were set.</exception>
    IRoutingSlipBuilder SetVariables(IEnumerable<KeyValuePair<string, object>> variables);
    void AddSubscription(RoutingSlipEventKind events = RoutingSlipEventKind.All);
    void AddTrackingNumber(Guid trackingNumber);
}