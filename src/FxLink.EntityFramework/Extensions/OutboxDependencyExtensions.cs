using FxLink.Abstractions;
using FxLink.EntityFramework.Outbox.Registries;
using FxLink.EntityFramework.Outbox.Repositories;
using FxLink.EntityFramework.Telemetry;
using FxLink.EntityFramework.Wrappers;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;

namespace FxLink.EntityFramework.Extensions;

public static class OutboxDependencyExtensions
{
    public static void EntityFrameworkOutbox(this IOutboxConfigurator configurator,
        Action<IOutboxEntityFrameworkConfigurator> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var services = configurator.Services;
        var efConfigurator = new OutboxEntityFrameworkConfigurator(services, registrationKey: null);
        options.Invoke(efConfigurator);
        efConfigurator.ValidateItSelf();

        services.AddScoped<IOutboxStore>(sp =>
        {
            var dbContext = sp.GetRequiredService<DbContextWrapped>().DbContext;
            return new TracedOutboxStore(new EfOutboxStore(dbContext), dbContext);
        });
        services.AddScoped<IPartitionLeaseStore>(sp =>
            new EfPartitionLeaseStore(sp.GetRequiredService<DbContextWrapped>().DbContext));
        configurator.Registry.RegisterDefault();
    }

    public static void EntityFrameworkOutbox(this IMessageOutboxConfigurator configurator,
        Action<IOutboxEntityFrameworkConfigurator> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var services = configurator.Services;
        var messageType = configurator.MessageType;
        var efConfigurator = new OutboxEntityFrameworkConfigurator(services, messageType);
        options.Invoke(efConfigurator);
        efConfigurator.ValidateItSelf();

        services.AddKeyedScoped<IOutboxStore>(messageType,
            (sp, key) =>
            {
                var dbContext = sp.GetRequiredKeyedService<DbContextWrapped>(key).DbContext;
                return new TracedOutboxStore(new EfOutboxStore(dbContext), dbContext);
            });
        services.AddKeyedScoped<IPartitionLeaseStore>(messageType,
            (sp, key) => new EfPartitionLeaseStore(sp.GetRequiredKeyedService<DbContextWrapped>(key).DbContext));
        configurator.Registry.RegisterKeyed(messageType);
    }
}
