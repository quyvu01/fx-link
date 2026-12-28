using Samples.Telemetry;
using System.Data;
using FxLink.Abstractions;
using FxLink.EntityFramework.Extensions;
using FxLink.EntityFramework.Registries;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using FxLink.Statics;
using JobConsumer.Contracts;
using JobConsumer.Videos;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.AddSampleTelemetry("JobConsumer.Videos");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new() { Title = "JobConsumer.Videos", Version = "v1" }));

var connectionString = builder.Configuration.GetConnectionString("Db") ??
    "Host=localhost;Port=5432;Username=postgres;Password=postgres;Database=fxlink_jobs";
builder.Services.AddDbContext<JobsDbContext>(o => o.UseNpgsql(connectionString));

builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);
    opts.AddRabbitMq(rabbit => rabbit.Host("localhost", "fxlink"));
    opts.UseRabbitMqDelayScheduler(); // the job state machines schedule their checks

    opts.AddJobConsumerStateMachines(job =>
        {
            job.ConcurrentMessageLimit = 1; // one conversion at a time on this instance
            job.SlotWaitTime = TimeSpan.FromSeconds(2);
            job.StatusCheckInterval = TimeSpan.FromSeconds(10);
            job.HeartbeatTimeout = TimeSpan.FromMinutes(1);
            job.FinalizeCompleted = false;
        })
        .EntityFrameworkRepository(ef =>
        {
            ef.SetIsolationLevel(IsolationLevel.ReadCommitted);
            ef.DbContextFactory(sp => sp.GetRequiredService<JobsDbContext>());
            // A lock per job instance in PostgreSQL, so the job, job type and attempt machines never overwrite each other.
            ef.UseConcurrencyMode(mode => mode.Pessimistic(SqlDialect.PostgreSql));
        });
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<JobsDbContext>().Database.Migrate();

// Submits a job and returns at once with its id; the conversion runs in the background.
app.MapPost("/videos/convert", async (string path, int? seconds, IPublisher publisher, CancellationToken token) =>
{
    var jobId = Id.New();
    await publisher.SubmitJobAsync<IConvertVideo>(jobId, new { VideoPath = path, Seconds = seconds ?? 5 }, token);
    return Results.Accepted($"/videos/{jobId}", new { jobId });
});

app.Run();
