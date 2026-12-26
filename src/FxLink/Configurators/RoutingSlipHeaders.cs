namespace FxLink.Configurators;

// Reserved header keys owned exclusively by FxLink.RoutingSlip — nobody else reads or writes them,
// so there's no risk of the multi-owner key collisions that motivated moving delivery/retry state
// out of headers in FxLink core. RoutingSlipContext is the only writer; the routing slip consumers the
// only reader. The itinerary, activity log and variables are not here: they travel in the message body.
// Kept internal: external code goes through IRoutingSlipContext/IExecuteContext, never these raw keys directly.
internal static class RoutingSlipHeaders
{
    internal const string TrackingNumberKey = "x-tracking-number";
    internal const string SubscriptionKey = "x-subscription";
}