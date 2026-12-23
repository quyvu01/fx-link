using FxLink.Entities;

namespace FxLink.Abstractions.RoutingSlip;

public interface IRoutingSlipBuilder
{
    IRoutingSlipBuilder AddActivity<TArguments>(TArguments arguments);
    IRoutingSlipBuilder AddVariable(string key, object value);
    void AddSubscription(RoutingSlipEventKind events = RoutingSlipEventKind.All);
    void AddTrackingNumber(Guid trackingNumber);
}