namespace FxLink.RabbitMq.Registries;

internal class ReceiveEndpointConfigurator : IReceiveEndpointConfigurator
{
    public bool AutoDelete { get; set; }
}