using System.Reflection;
using FxLink.Abstractions;
using FxLink.Registries;
using FxLink.Registries.Implementations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FxLink.Extensions;

public static class ConsumerRegistrationExtensions
{
    extension(IConfigurator configurator)
    {
        public void AddConsumersFromAssemblies(Assembly assembly)
        {
            var consumerTypes = assembly.DefinedTypes
                .Where(type => typeof(IConsumer).IsAssignableFrom(type) && type.IsClosedConcreteType());
            foreach (var consumerType in consumerTypes) ((Configurator)configurator)?.AddConsumer(consumerType);
        }

        public void AddConsumersFromAssemblies(params Assembly[] assemblies)
        {
            foreach (var assembly in assemblies) configurator.AddConsumersFromAssemblies(assembly);
        }

        public void AddConsumeObserver<TConsumeObserver>() where TConsumeObserver : IConsumeObserver
        {
            configurator.Services.TryAddEnumerable(
                ServiceDescriptor.Scoped(typeof(IConsumeObserver), typeof(TConsumeObserver)));
        }
    }
}