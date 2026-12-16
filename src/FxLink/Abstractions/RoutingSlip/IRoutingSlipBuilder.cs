using FxLink.Entities;

namespace FxLink.Abstractions.RoutingSlip;

public interface IRoutingSlipBuilder
{
    IRoutingSlipBuilder AddArgument<TArguments>(TArguments arguments);
    IRoutingSlipBuilder SetVariable(string key, object value);

    /// <summary>
    /// Sends the events of this slip (<see cref="RoutingSlipEvent"/>) to <paramref name="queue"/>. Only a consumer
    /// configured with <c>options.Destination&lt;RoutingSlipEvent&gt;(queue)</c> in its consumer definition receives
    /// them: the destination is not created by this call. On NATS, SQS and Service Bus an event sent to a destination
    /// nobody listens on is dropped, with a warning logged on the first publish to it.
    /// </summary>
    void AddSubscription(Uri queue, RoutingSlipEventKind events = RoutingSlipEventKind.All);
    void AddTrackingNumber(Guid trackingNumber);
}