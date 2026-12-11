using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace FxLink.Aws.Sqs.Extensions;

internal static class SqsNamingExtensions
{
    private static readonly ConcurrentDictionary<Type, string> TopicNameCache = new();
    private static readonly ConcurrentDictionary<Type, string> QueueNameCache = new();

    // Applies to both message types (topic names) and consumer types (queue names) — SNS/SQS
    // names only allow alphanumerics, hyphens and underscores (no dots), unlike AMQP's exchange/
    // queue names, so "Namespace.TypeName" has to be re-punctuated rather than reused verbatim.
    extension(Type type)
    {
        // One SNS topic per message type — the fan-out point, mirrors RabbitMq's fanout exchange.
        internal string GetTopicName()
        {
            ArgumentNullException.ThrowIfNull(type);
            return TopicNameCache.GetOrAdd(type, static t => SanitizeTopic($"{t.Namespace}.{GetSafeTypeName(t)}"));
        }

        // One SQS queue per consumer type — subscribed to every topic it consumes.
        internal string GetQueueName()
        {
            ArgumentNullException.ThrowIfNull(type);
            return QueueNameCache.GetOrAdd(type, static t => SanitizeQueue($"{t.Namespace}.{GetSafeTypeName(t)}"));
        }
    }

    extension(string queueName)
    {
        // Per-queue DLQ — a hyphen, not a dot, since queueName is already sanitized and a plain
        // "." here would just get stripped right back out by the next Sanitize() call anyway.
        internal string DeadLetterQueueName() => $"{queueName}-deadletter";
    }

    private const int MaxTopicNameLength = 256;

    // 80 is SQS's limit; the rest is room for the "-deadletter" queue that goes with every queue.
    private const int MaxQueueNameLength = 80 - 11;

    // Also run over user-supplied custom names (IMessageConfigurator.Name(...),
    // ReceivedEndpoint(...)) — a name that's valid on another transport, or that simply contains
    // dots, would otherwise fail CreateTopic/CreateQueue outright instead of just being renamed.
    internal static string Sanitize(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var c in name.ToLowerInvariant())
            builder.Append(char.IsAsciiLetterOrDigit(c) || c is '_' ? c : '-');
        return builder.ToString();
    }

    internal static string SanitizeTopic(string name) => Shorten(Sanitize(name), MaxTopicNameLength);

    internal static string SanitizeQueue(string name) => Shorten(Sanitize(name), MaxQueueNameLength);

    // A name over the limit is cut and suffixed with a hash of the whole name: stable, and two long names
    // sharing a prefix never collide.
    private static string Shorten(string name, int maxLength)
    {
        if (name.Length <= maxLength) return name;
        const int hashLength = 8;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..hashLength].ToLowerInvariant();
        return $"{name[..(maxLength - hashLength - 1)]}-{hash}";
    }

    // Unique across closed generics (Fault<A> vs Fault<B> both have the raw Name "Fault`1").
    private static string GetSafeTypeName(Type type)
    {
        if (!type.IsGenericType) return type.Name;
        var backtick = type.Name.IndexOf('`');
        var baseName = backtick >= 0 ? type.Name[..backtick] : type.Name;
        return $"{baseName}-{string.Join('-', type.GetGenericArguments().Select(GetSafeTypeName))}";
    }
}
