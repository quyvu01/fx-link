namespace FxLink.Implementations.JobService;

/// <summary>A job type this instance can run; announced to the JobType state machine by the heartbeat.</summary>
internal sealed record JobTypeRegistration(Guid JobTypeId);
