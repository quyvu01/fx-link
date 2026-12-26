using System.Collections.Concurrent;
using FxLink.Abstractions;
using FxLink.Abstractions.RoutingSlip;
using FxLink.Entities;
using FxLink.Exceptions;
using FxLink.Statics;
using FxLink.Implementations.RoutingSlip;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FxLink.Registries.Implementations;

internal sealed class RoutingSlipConfigurator(IServiceCollection services) : IRoutingSlipConfigurator
{
    internal IReadOnlyDictionary<Type, List<Type>> MessageKeys => _messageKeys;
    private readonly ConcurrentDictionary<Type, List<Type>> _messageKeys = [];
    private readonly HashSet<ActivityData> _activitiesData = [];
    private readonly Dictionary<Type, string> _dynamicDestinations = [];

    public IRoutingSlipConfigurator AddActivity<TActivity>() where TActivity : IExecuteActivity =>
        AddActivityInternal(typeof(TActivity));

    public IRoutingSlipConfigurator AddActivity<TActivity>(Uri uri) where TActivity : IExecuteActivity
    {
        ArgumentNullException.ThrowIfNull(uri);
        var destination = uri.ToString();
        var name = DestinationName.Normalize(destination);
        var clash = _dynamicDestinations
            .FirstOrDefault(d => d.Key != typeof(TActivity) && DestinationName.Normalize(d.Value) == name);
        if (clash.Key is not null)
            throw new RoutingSlipException.DuplicateDestination(destination, clash.Key, typeof(TActivity));
        _dynamicDestinations[typeof(TActivity)] = destination;
        return AddActivityInternal(typeof(TActivity));
    }

    private RoutingSlipConfigurator AddActivityInternal(Type activityType)
    {
        foreach (var @interface in activityType.GetInterfaces())
        {
            if (!@interface.IsGenericType) continue;
            var typeDefinition = @interface.GetGenericTypeDefinition();
            var args = @interface.GetGenericArguments();
            if (typeDefinition == typeof(IExecuteActivity<>))
            {
                _activitiesData.Add(new ActivityData(activityType, args.First()));
                continue;
            }

            if (typeDefinition == typeof(IExecuteActivity<,>))
                _activitiesData.Add(new ActivityData(activityType, args.First(), args.Last()));
        }

        return this;
    }

    internal void Build()
    {
        services.AddSingleton<IDynamicActivityRegistry>(new DynamicActivityRegistry(_dynamicDestinations));

        foreach (var activityData in _activitiesData)
        {
            RegisterConsumer(activityData);

            if (activityData.LogsType is null)
            {
                var singleArgsServiceType = typeof(IExecuteActivity<>)
                    .MakeGenericType(activityData.ArgumentsType);
                services.TryAddEnumerable(new ServiceDescriptor(singleArgsServiceType, activityData.ActivityType,
                    ServiceLifetime.Scoped));
                continue;
            }

            var fullArgsServiceType = typeof(IExecuteActivity<,>)
                .MakeGenericType(activityData.ArgumentsType, activityData.LogsType);
            services.TryAddEnumerable(new ServiceDescriptor(fullArgsServiceType, activityData.ActivityType,
                ServiceLifetime.Scoped));
        }
    }

    private void RegisterConsumer(ActivityData activityData)
    {
        var (activityType, argumentsType, logsType) = activityData;
        RegisterConsumer(activityType, argumentsType);
        if (logsType is not null) RegisterConsumer(activityType, typeof(ActivityLogEntry));
        // Opted into Uri addressing (AddActivity<TActivity>(uri)) — also give it a queue on the
        // shared DynamicRoutingMessage exchange, alongside its normal typed-argument one.
        if (_dynamicDestinations.ContainsKey(activityType))
            RegisterConsumer(activityType, typeof(DynamicRoutingMessage));
    }

    private void RegisterConsumer(Type serviceKey, Type messageType)
    {
        var messageWrapped = typeof(RoutingSlipMessageWrapped<>).MakeGenericType(messageType);
        var serviceType = typeof(IConsumer<>).MakeGenericType(messageWrapped);
        var implementType = messageType == typeof(ActivityLogEntry) ? typeof(RoutingSlipCompensateConsumer)
            : messageType == typeof(DynamicRoutingMessage) ? typeof(RoutingSlipDynamicConsumer)
            : typeof(RoutingSlipActivityConsumer<>).MakeGenericType(messageType);

        // Keyed by the activity: the consumer is the same class for every activity of a message type, so the key is
        // what tells which activity a delivery is for.
        services.TryAddEnumerable(new ServiceDescriptor(serviceType, serviceKey,
            implementationType: implementType, ServiceLifetime.Scoped));
        var keys = _messageKeys.GetOrAdd(messageWrapped, _ => []);
        if (!keys.Contains(serviceKey)) keys.Add(serviceKey);
    }

    private record ActivityData(Type ActivityType, Type ArgumentsType, Type LogsType = null);
}