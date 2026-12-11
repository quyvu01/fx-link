namespace FxLink.RabbitMq.Registries;

public interface IReceiveEndpointConfigurator
{
    bool AutoDelete { set; }
}