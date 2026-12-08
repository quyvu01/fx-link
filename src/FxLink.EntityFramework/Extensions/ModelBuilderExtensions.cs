using System.Text.Json;
using FxLink.Entities;
using FxLink.EntityFramework.Inbox.Entities;
using FxLink.EntityFramework.Outbox.Entities;
using FxLink.Abstractions.StateMachine;
using FxLink.Implementations.JobService.JobStateMachines;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FxLink.EntityFramework.Extensions;

public static class ModelBuilderExtensions
{
    public static void StateMachineInstanceVersion<TInstance>(this EntityTypeBuilder<TInstance> entityTypeBuilder)
        where TInstance : class, IStateMachineInstance, IVersion =>
        entityTypeBuilder.Property(x => x.Version).IsConcurrencyToken();

    // The comparer is required: the state machine mutates these lists in place, and without it EF sees no change.
    private static void HasJsonListConversion<T>(this PropertyBuilder<List<T>> property) =>
        property.HasConversion(
            list => JsonSerializer.Serialize(list, JsonSerializerOptions.Default),
            json => JsonSerializer.Deserialize<List<T>>(json, JsonSerializerOptions.Default),
            new ValueComparer<List<T>>(
                (left, right) => left.SequenceEqual(right),
                list => list.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
                list => list.ToList()));

    extension(ModelBuilder modelBuilder)
    {
        public EntityTypeBuilder<TInstance> AddStateMachineInstance<TInstance>()
            where TInstance : class, IStateMachineInstance
        {
            var entityBuilder = modelBuilder.Entity<TInstance>();
            entityBuilder.HasKey(x => x.CorrelationId);
            return entityBuilder;
        }

        public ModelBuilder AddJobConsumerInstances() // Todo: Add options params to set some value like tableName...
        {
            var jobStateMachineInstance = modelBuilder.Entity<JobStateMachineInstance>();
            jobStateMachineInstance.HasKey(x => x.CorrelationId);
            jobStateMachineInstance.Property(x => x.Version).IsConcurrencyToken();

            var jobTypeStateMachineInstance = modelBuilder.Entity<JobTypeStateMachineInstance>();
            jobTypeStateMachineInstance.HasKey(x => x.CorrelationId);
            jobTypeStateMachineInstance.Property(x => x.Version).IsConcurrencyToken();
            jobTypeStateMachineInstance.Property(x => x.ActiveJobs).HasJsonListConversion();
            jobTypeStateMachineInstance.Property(x => x.Instances).HasJsonListConversion();

            var jobAttemptStateMachineInstance = modelBuilder.Entity<JobAttemptStateMachineInstance>();
            jobAttemptStateMachineInstance.HasKey(x => x.CorrelationId);
            jobAttemptStateMachineInstance.Property(x => x.Version).IsConcurrencyToken();

            return modelBuilder;
        }
    }

    extension(ModelBuilder modelBuilder)
    {
        public void AddOutboxMessageEntity()
        {
            modelBuilder.Entity<OutboxMessage>(builder =>
            {
                builder.HasKey(m => m.Id);
                builder.Property(m => m.Id).ValueGeneratedNever();
                builder.Property(m => m.Sequence).ValueGeneratedOnAdd();
                builder.HasIndex(m => new { m.PartitionKey, m.Sequence });
            });

            modelBuilder.Entity<OutboxPartitionLease>(builder =>
            {
                builder.HasKey(l => l.PartitionKey);
                builder.Property(l => l.PartitionKey).ValueGeneratedNever();
                builder.Property(l => l.Version).IsConcurrencyToken();
            });
        }

        public void AddInboxRecordEntity()
        {
            modelBuilder.Entity<InboxRecord>(builder =>
            {
                builder.HasKey(r => new { r.ConsumerKey, r.MessageId });
                builder.Property(r => r.Version).IsConcurrencyToken();
            });
        }
    }
}