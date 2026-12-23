using FxLink.EntityFramework.Extensions;
using Microsoft.EntityFrameworkCore;

namespace JobConsumer.Videos;

public sealed class JobsDbContext(DbContextOptions<JobsDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // The state of every job, job type and job attempt: it is what lets a job survive a restart.
        modelBuilder.AddJobConsumerInstances();
        base.OnModelCreating(modelBuilder);
    }
}
