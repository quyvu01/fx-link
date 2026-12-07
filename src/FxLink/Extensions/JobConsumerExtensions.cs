using FxLink.Abstractions;
using FxLink.Abstractions.JobService;
using FxLink.Implementations.JobService;
using FxLink.Registries;
using FxLink.Registries.Implementations;
using FxLink.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace FxLink.Extensions;

public static class JobConsumerExtensions
{
    public static void AddJobConsumerStateMachines(this IConfigurator configurator,
        Action<IJobConsumerConfigurator> options)
    {
        var jobConsumerConfigurator = new JobConsumerConfigurator();
        options?.Invoke(jobConsumerConfigurator);
        configurator.Services.AddSingleton<IJobConsumerConfigurator>(jobConsumerConfigurator);
    }

    extension(IPublisher publisher)
    {
        public Task SubmitJobAsync<TJob>(TJob job, CancellationToken token = default) where TJob : class
        {
            var jobRequest = new JobRequest<TJob> { Job = job };
            return publisher.PublishAsync<IJobRequest<TJob>>(jobRequest, token);
        }

        public Task SubmitJobAsync<TJob>(object job, CancellationToken token = default) where TJob : class
        {
            var jobAsObject = MessageContractActivator.CreateFrom<TJob>(job);
            return publisher.SubmitJobAsync(jobAsObject, token);
        }
    }
}