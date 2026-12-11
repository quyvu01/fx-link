namespace FxLink.Abstractions;

/// <summary>
/// A consumer whose messages concern one particular service instance, such as "start this job here". Every
/// instance needs its own queue for it and receives a copy of each message, then keeps the ones addressed to
/// it. With the usual shared queue, a message would go to whichever instance is free.
/// </summary>
internal interface IInstanceConsumer
{
    /// <summary>
    /// For brokers that cannot tie an endpoint to a connection: how long a per-instance endpoint may sit unused
    /// before the broker removes it (MassTransit's default for temporary endpoints).
    /// </summary>
    static readonly TimeSpan EndpointIdleTimeout = TimeSpan.FromMinutes(5);
}
