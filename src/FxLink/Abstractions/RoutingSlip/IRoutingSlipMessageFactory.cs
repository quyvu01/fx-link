namespace FxLink.Abstractions.RoutingSlip;

// Only the key a factory is looked up by: RoutingSlipSender asks the container for IRoutingSlipMessageFactory<> of a step's
// type and uses it as a RoutingSlipMessageFactory, whose CreateWrapped needs no type argument at the call site.
internal interface IRoutingSlipMessageFactory<TMessage> where TMessage : class;
