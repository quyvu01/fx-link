namespace FxLink.Supervision;

/// <summary>
/// A send or receive failed because the broker cannot be reached (it is down, the network to it is, or what it needs
/// to send to is missing), as opposed to the message being wrong. Every transport raises this one type, with the
/// original exception inside, so the caller does not have to know each SDK's exceptions. A message that fails with it
/// is kept and sent again later; it is never counted against the message.
/// </summary>
public sealed class BrokerUnavailableException(string message, Exception innerException)
    : Exception(message, innerException);
