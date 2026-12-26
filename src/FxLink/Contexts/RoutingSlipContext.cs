using FxLink.Configurators;
using FxLink.Entities;

namespace FxLink.Contexts;

internal sealed class RoutingSlipContext : PublishContext, IRoutingSlipContext
{
    public RoutingSlipContext(IHeaders headers, Guid correlationId) : base(headers, correlationId)
    {
    }

    public RoutingSlipContext(IContext context) : base(context)
    {
    }
    
    public IHeaders Variables { get; set; }

    public Guid TrackingNumber
    {
        get => Headers.Get<Guid>(RoutingSlipHeaders.TrackingNumberKey);
        internal set => Headers.Set(RoutingSlipHeaders.TrackingNumberKey, value);
    }

    public RoutingSlipSubscription Subscription
    {
        get => Headers.Get<RoutingSlipSubscription>(RoutingSlipHeaders.SubscriptionKey);
        internal set
        {
            if (value is null) return;
            Headers.Set(RoutingSlipHeaders.SubscriptionKey, value);
        }
    }
}