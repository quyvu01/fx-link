namespace FxLink.Abstractions;

/// <summary>
/// A message that is addressed to one destination instead of to every consumer of its type. A transport
/// publishes it to an exchange/topic/subject of its own, named after <see cref="Destination"/>, and only the
/// consumers registered for that destination listen there.
/// </summary>
internal interface IDestinationMessage
{
    string Destination { get; }
}
