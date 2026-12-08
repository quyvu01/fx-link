using FxLink.Abstractions;
using FxLink.Abstractions.JobService;
using FxLink.Implementations.JobService;
using FxLink.Implementations.JobService.JobStateMachines;
using FxLink.Registries;
using FxLink.Registries.Implementations;
using FxLink.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace FxLink.Extensions;

public static class JobConsumerExtensions
{
    public static IJobConsumerConfigurator AddJobConsumerStateMachines(this IConfigurator configurator,
        Action<IJobConsumerConfigurator> options)
    {
        var jobConsumerConfigurator = new JobConsumerConfigurator();
        options?.Invoke(jobConsumerConfigurator);
        configurator.Services.AddSingleton<IJobConsumerConfigurator>(jobConsumerConfigurator);

        configurator.AddStateMachines(cfg =>
        {
            cfg.Of<JobStateMachine>(x => jobConsumerConfigurator.JobStateMachineSetupCallback = () => x);
            cfg.Of<JobTypeStateMachine>(x => jobConsumerConfigurator.JobTypeStateMachineSetupCallback = () => x);
            cfg.Of<JobAttemptStateMachine>(x => jobConsumerConfigurator.JobAttemptStateMachineSetupCallback = () => x);
        });
        return jobConsumerConfigurator;
    }

    extension(IPublisher publisher)
    {
        public Task CancelJobAsync(Guid jobId, string reason = null, CancellationToken token = default) =>
            publisher.PublishAsync<ICancelJob>(
                MessageContractActivator.CreateFrom<ICancelJob>(new { JobId = jobId, Reason = reason }), token);

        public Task RetryJobAsync(Guid jobId, CancellationToken token = default) =>
            publisher.PublishAsync<IRetryJob>(
                MessageContractActivator.CreateFrom<IRetryJob>(new { JobId = jobId }), token);

        public Task FinalizeJobAsync(Guid jobId, CancellationToken token = default) =>
            publisher.PublishAsync<IFinalizeJob>(
                MessageContractActivator.CreateFrom<IFinalizeJob>(new { JobId = jobId }), token);

        public Task SubmitJobAsync<TJob>(Guid id, TJob job, CancellationToken token = default) where TJob : class
        {
            var jobRequest = new JobSubmit<TJob>(id, job);
            return publisher.PublishAsync<IJobSubmit<TJob>>(jobRequest, token);
        }

        public Task SubmitJobAsync<TJob>(Guid id, object job, CancellationToken token = default) where TJob : class
        {
            var jobAsObject = MessageContractActivator.CreateFrom<TJob>(job);
            return publisher.SubmitJobAsync(id, jobAsObject, token);
        }
    }
}