using FxLink.Abstractions;
using FxLink.Registries;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FxLink.Extensions;

public static class PublisherExtensions
{
    extension(IConfigurator configurator)
    {
        public void AddPublishObserver<TPublishObserver>() where TPublishObserver : IPublishObserver
        {
            configurator.Services.TryAddEnumerable(
                ServiceDescriptor.Scoped(typeof(IPublishObserver), typeof(TPublishObserver)));
        }
    }
}