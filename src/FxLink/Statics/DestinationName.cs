using System.Text;
using FxLink.Abstractions;

namespace FxLink.Statics;

/// <summary>
/// Turns a destination (usually a Uri) into a name every transport accepts inside an exchange, topic,
/// queue or subject name: lowercase letters, digits, '-' and '_' only. No '.': SQS does not allow it, and two
/// destinations that differ only by '.' and '-' must not end up as different names on one transport and the same on another.
/// </summary>
internal static class DestinationName
{
    /// <summary>
    /// The same destination always gives the same name. Scheme and host are case-insensitive (the path is
    /// kept as typed, only its characters are made safe), and any run of other characters becomes one '-'.
    /// </summary>
    internal static string Normalize(string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var text = Uri.TryCreate(destination, UriKind.Absolute, out var uri)
            ? uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped)
            : destination.Trim();

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var safe = char.IsAsciiLetterOrDigit(c) || c is '_';
            if (safe) builder.Append(char.ToLowerInvariant(c));
            else if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
        }

        var name = builder.ToString().Trim('-');
        if (name.Length == 0)
            throw new ArgumentException($"Destination '{destination}' has no usable characters.",
                nameof(destination));
        return name;
    }

    /// <summary>The destination name of a message, or null when it is not addressed.</summary>
    internal static string Of(object message) =>
        message is IDestinationMessage { Destination: { Length: > 0 } destination } ? Normalize(destination) : null;
}
