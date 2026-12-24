namespace FxLink.Abstractions;

/// <summary>
/// Implemented by a broker connector that can tell, from an exception thrown while sending, that the broker (or the
/// way to it) is the problem and not the message.
/// </summary>
/// <remarks>
/// For a transport with no connection to read, such as one that talks HTTP. The outbox dispatcher asks it about every
/// failed send: a failure it recognises is not counted as an attempt at the message, so a message waits out the outage
/// instead of being dead-lettered, even when it is the only message waiting. See also <see cref="IBrokerAvailability"/>.
/// </remarks>
public interface IBrokerFailureClassifier
{
    /// <summary>True when <paramref name="exception"/> says the broker is unreachable, throttling or failing.</summary>
    bool IsBrokerUnavailable(Exception exception);
}
