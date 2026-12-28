using FxLink.Entities;

namespace FxLink.Abstractions.RoutingSlip;

public interface IRoutingSlipBuilder
{
    IRoutingSlipBuilder AddActivity<TArguments>(TArguments arguments) where TArguments : class;
    IRoutingSlipBuilder AddVariable(string key, object value);
    IRoutingSlipBuilder SetVariables(IEnumerable<KeyValuePair<string, object>> variables);
    void AddSubscription(RoutingSlipEventKind events = RoutingSlipEventKind.All);
    void AddTrackingNumber(Guid trackingNumber);
}