namespace FxLink.Registries;

// The destination one consumer was configured to receive a message type on (IConsumerConfigurator.Destination).
// Destination is already normalized, see DestinationName.
internal interface IConsumerDestinationOption : IOption
{
    string Destination { get; }
}

internal sealed record ConsumerDestinationOption(string Destination) : IConsumerDestinationOption;
