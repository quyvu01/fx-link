using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace FxLink.Statics;

/// <summary>
/// Warns, once per destination, when something is published to a destination that nobody listens on. NATS, SQS and
/// Service Bus accept such a message and drop it without a word (RabbitMQ reports it as unroutable itself), which is
/// how a routing slip event sent to a subscription nobody configured ends up lost.
/// </summary>
internal static class DestinationListenerCheck
{
    private static readonly ConcurrentDictionary<string, byte> Checked = [];

    /// <param name="logger">Where the warning goes. Null means the check is skipped altogether, the broker is not asked.</param>
    /// <param name="transport">The transport's name, for the log and to keep the keys of two transports apart.</param>
    /// <param name="key">What identifies the destination on the broker (a subject, a topic ARN, a topic name).</param>
    /// <param name="destination">The destination as the message names it (normalized, see <see cref="DestinationName"/>).</param>
    /// <param name="hasListeners">Asks the broker whether anything is bound to it.</param>
    public static async Task WarnWhenUnlistenedAsync(ILogger logger, string transport, string key, string destination,
        Func<Task<bool>> hasListeners)
    {
        if (logger is null || !Checked.TryAdd($"{transport}|{key}", 0)) return;
        try
        {
            if (await hasListeners()) return;
            logger.LogWarning(
                "[{Transport}] Published to destination {Destination} ({Key}) but nothing listens on it, so the " +
                "message will be dropped. Configure a consumer with Destination<TMessage>(uri) for it (a consumer " +
                "in another service may simply not have started yet; this is only checked on the first publish).",
                transport, destination, key);
        }
        catch (Exception ex)
        {
            // A broker that cannot answer the question must not break the publish: forget it and ask next time.
            Checked.TryRemove($"{transport}|{key}", out _);
            logger.LogDebug(ex, "[{Transport}] Could not check whether {Key} has listeners.", transport, key);
        }
    }
}