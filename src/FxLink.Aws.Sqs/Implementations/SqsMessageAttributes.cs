using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace FxLink.Aws.Sqs.Implementations;

internal static partial class SqsMessageAttributes
{
    // What SQS and SNS accept on one message.
    internal const int MaxAttributes = 10;

    private const string MessageTypeName = "MessageType";
    private const string ReplyToName = "ReplyTo";

    private static int _overflowWarned;

    [GeneratedRegex(@"^[A-Za-z0-9_\-]+(\.[A-Za-z0-9_\-]+)*$")]
    private static partial Regex ValidName();

    /// <summary>
    /// The attributes of a message: the message type (and where to reply) that FxLink itself reads, then the headers
    /// ITransportHeaderBuilder produced, so that a reader that does not use FxLink sees them. As with MassTransit, every
    /// header goes unless <paramref name="allow"/> says otherwise. A queue takes ten attributes at most, so what does
    /// not fit is left out with a warning, rather than failing the publish; an attribute name SQS would refuse is left
    /// out too.
    /// </summary>
    internal static IReadOnlyList<KeyValuePair<string, string>> Create(string messageTypeName, string replyToQueueUrl,
        IReadOnlyDictionary<string, string> headers, Func<string, string, bool> allow, ILogger logger)
    {
        var result = new List<KeyValuePair<string, string>> { new(MessageTypeName, messageTypeName) };
        if (replyToQueueUrl is { Length: > 0 }) result.Add(new KeyValuePair<string, string>(ReplyToName, replyToQueueUrl));
        if (headers is null) return result;

        List<string> dropped = null;
        foreach (var (name, value) in headers)
        {
            if (string.IsNullOrEmpty(value) || !IsValidName(name) ||
                name.Equals(MessageTypeName, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(ReplyToName, StringComparison.OrdinalIgnoreCase) ||
                allow is not null && !allow(name, value))
                continue;
            if (result.Count >= MaxAttributes)
            {
                (dropped ??= []).Add(name);
                continue;
            }

            result.Add(new KeyValuePair<string, string>(name, value));
        }

        if (dropped is not null && Interlocked.Exchange(ref _overflowWarned, 1) == 0)
            logger?.LogWarning(
                "A message has more headers than the {Max} attributes SQS allows; left out: {Headers}. Narrow " +
                "what is copied with AllowTransportHeader. This is logged once.", MaxAttributes,
                string.Join(", ", dropped));
        return result;
    }

    // 1 to 256 characters of letters, digits, underscore, hyphen and period; no leading, trailing or repeated
    // period, and not starting with "AWS." or "Amazon.".
    internal static bool IsValidName(string name) =>
        name is { Length: > 0 and <= 256 } && ValidName().IsMatch(name) &&
        !name.StartsWith("aws.", StringComparison.OrdinalIgnoreCase) &&
        !name.StartsWith("amazon.", StringComparison.OrdinalIgnoreCase);
}
