namespace FxLink.Implementations;

/// <summary>Identifies this service instance (this container) for as long as it lives.</summary>
internal sealed class ServiceInstanceIdentity
{
    public Guid Id { get; } = Statics.Id.New();
}
