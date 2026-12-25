using System.Collections;
using System.Globalization;
using System.Text.Json;
using FxLink.Abstractions;
using FxLink.Configurators;
using FxLink.Contexts;

namespace FxLink.Implementations;

internal sealed class TransportHeaderBuilder : ITransportHeaderBuilder
{
    // What a Service Bus application property can hold (32767 bytes of UTF-16); MassTransit trims to it there and
    // nowhere else. A stack trace is the value that gets near it. Applied to every transport so that what one broker
    // shows, the others show.
    internal const int MaxValueLength = 16383;

    public IReadOnlyDictionary<string, string> Build(IContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [MessagingConstants.Headers.MessageIdKey] = context.MessageId.ToString("D"),
            [MessagingConstants.Headers.CorrelationIdKey] = context.CorrelationId.ToString("D")
        };
        if (context.SentTime is { } sent)
            result[MessagingConstants.Headers.SentTimeKey] =
                DateTime.SpecifyKind(sent, sent.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : sent.Kind)
                    .ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        var headers = context.Headers;
        foreach (var (name, value) in headers)
            if (!IsKeptInTheBody(name))
                Add(result, name, value);

        // The reason a message ends up dead-lettered is what an operator looks for on the broker first. The exception
        // of a failure that is only retried is not worth a copy per attempt, so it stays in the body.
        if (headers.Get<string>(MessagingConstants.Headers.DeliveryKindKey) ==
            MessagingConstants.DeliveryKinds.DeadLetter)
        {
            AddFrom(headers, result, MessagingConstants.Headers.ExceptionTypeKey,
                MessagingConstants.Headers.FaultTypeKey);
            AddFrom(headers, result, MessagingConstants.Headers.ExceptionMessageKey,
                MessagingConstants.Headers.FaultMessageKey);
            AddFrom(headers, result, MessagingConstants.Headers.ExceptionStackTraceKey,
                MessagingConstants.Headers.FaultStackTraceKey);
        }

        return result;
    }

    // The routing slip's itinerary, activity log and variables grow with the slip and carry business data.
    private static bool IsKeptInTheBody(string name) =>
        name is MessagingConstants.Headers.ExceptionTypeKey or MessagingConstants.Headers.ExceptionMessageKey
            or MessagingConstants.Headers.ExceptionStackTraceKey
            or RoutingSlipHeaders.RemainingItineraryKey or RoutingSlipHeaders.ActivityLogKey ||
        name.StartsWith(RoutingSlipHeaders.VariablePrefix, StringComparison.OrdinalIgnoreCase);

    private static void AddFrom(IHeaders headers, Dictionary<string, string> result, string name, string asName)
    {
        if (headers.TryGetHeader(name, out var value)) Add(result, asName, value);
    }

    // A standard header already in the result is not replaced by a header of the same name.
    private static void Add(Dictionary<string, string> result, string name, object value)
    {
        if (value is null || result.ContainsKey(name) || ToText(value) is not { } text) return;
        result[name] = text.Length > MaxValueLength ? text[..MaxValueLength] : text;
    }

    // A header set in this process is a CLR value; one read back from a body is a JsonElement.
    private static string ToText(object value) => value switch
    {
        string text => text,
        JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
        JsonElement element => element.GetRawText(),
        DateTime dateTime => dateTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset offset => offset.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        bool flag => flag ? "true" : "false",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable and not string => JsonSerializer.Serialize(value, MessagingConstants.JsonSerializerOptions),
        _ => value.ToString()
    };
}
