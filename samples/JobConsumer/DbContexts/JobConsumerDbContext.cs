using FxLink.EntityFramework.Extensions;
using Microsoft.EntityFrameworkCore;

namespace JobConsumer.DbContexts;

public class JobConsumerDbContext(DbContextOptions<JobConsumerDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddJobConsumerInstances();
        base.OnModelCreating(modelBuilder);
    }
}