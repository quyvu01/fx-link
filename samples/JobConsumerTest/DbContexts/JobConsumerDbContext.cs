using FxLink.EntityFramework.Extensions;
using Microsoft.EntityFrameworkCore;

namespace JobConsumerTest.DbContexts;

public class JobConsumerDbContext(DbContextOptions<JobConsumerDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddJobConsumerInstances();
        base.OnModelCreating(modelBuilder);
    }
}