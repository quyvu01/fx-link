using FxLink.Entities;

namespace FxLink.Abstractions.RoutingSlip;

public interface IRoutingSlipBuilder
{
    IRoutingSlipBuilder AddArgument<TArguments>(TArguments arguments);
    IRoutingSlipBuilder SetVariable(string key, object value);
    void AddSubscription(RoutingSlipEventKind events = RoutingSlipEventKind.All);
    void AddTrackingNumber(Guid trackingNumber);
}