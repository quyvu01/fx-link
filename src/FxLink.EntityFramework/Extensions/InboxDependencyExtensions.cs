using FxLink.Abstractions;
using FxLink.EntityFramework.Inbox.Registries;
using FxLink.EntityFramework.Inbox.Repositories;
using FxLink.EntityFramework.Telemetry;
using FxLink.EntityFramework.Wrappers;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;

namespace FxLink.EntityFramework.Extensions;

public static class InboxDependencyExtensions
{
    public static void EntityFrameworkInbox(this IInboxConfigurator configurator,
        Action<IInboxEntityFrameworkConfigurator> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var services = configurator.Services;
        var efConfigurator = new InboxEntityFrameworkConfigurator(services, registrationKey: null);
        options.Invoke(efConfigurator);
        efConfigurator.ValidateItSelf();

        services.AddScoped<IInboxStore>(sp =>
        {
            var dbContext = sp.GetRequiredService<DbContextWrapped>().DbContext;
            return new TracedInboxStore(new EfInboxStore(dbContext, sp.GetRequiredService<IServiceScopeFactory>(),
                static renewalServices => renewalServices.GetRequiredService<DbContextWrapped>().DbContext), dbContext);
        });
        configurator.Registry.RegisterDefault();
    }

    public static void EntityFrameworkInbox(this IMessageInboxConfigurator configurator,
        Action<IInboxEntityFrameworkConfigurator> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var services = configurator.Services;
        var messageType = configurator.MessageType;
        var efConfigurator = new InboxEntityFrameworkConfigurator(services, messageType);
        options.Invoke(efConfigurator);
        efConfigurator.ValidateItSelf();

        services.AddKeyedScoped<IInboxStore>(messageType,
            (sp, key) =>
            {
                var dbContext = sp.GetRequiredKeyedService<DbContextWrapped>(key).DbContext;
                return new TracedInboxStore(new EfInboxStore(dbContext, sp.GetRequiredService<IServiceScopeFactory>(),
                    renewalServices => renewalServices.GetRequiredKeyedService<DbContextWrapped>(key).DbContext),
                    dbContext);
            });
        configurator.Registry.RegisterKeyed(messageType);
    }
}
