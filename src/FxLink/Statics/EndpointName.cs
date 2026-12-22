namespace FxLink.Statics;

/// <summary>The name a consumer's endpoint address gives to its queue, subscription or durable consumer.</summary>
internal static class EndpointName
{
    /// <summary>
    /// How long an endpoint may sit idle before it is deleted: null for one that is kept, the time given to
    /// <c>AutoDeleteOnIdle</c>, or <see cref="Abstractions.IInstanceConsumer.EndpointIdleTimeout"/> when it gave none.
    /// </summary>
    internal static TimeSpan? IdleTimeoutOf(Registries.IConsumerEndpointConfigurator endpoint) =>
        endpoint is { IsAutoDelete: true }
            ? endpoint.DeleteOnIdleTime ?? Abstractions.IInstanceConsumer.EndpointIdleTimeout
            : null;

    /// <summary>
    /// <c>queue:orders</c> and <c>orders</c> both give <c>orders</c>; for an address with a host
    /// (<c>rabbitmq://host/orders</c>) it is the path. The name is kept as typed: each transport makes it valid for itself.
    /// </summary>
    internal static string Of(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var name = endpoint.IsAbsoluteUri ? Uri.UnescapeDataString(endpoint.AbsolutePath) : endpoint.OriginalString;
        name = name.Trim('/');
        if (name.Length == 0)
            throw new ArgumentException($"Endpoint '{endpoint}' has no name.", nameof(endpoint));
        return name;
    }
}
