using FxLink.Entities;

namespace FxLink.Contexts;

public interface IRoutingSlipContext : IPublishContext
{
    IHeaders Variables { get; }
    Guid TrackingNumber { get; }
    RoutingSlipSubscription Subscription { get; }
}