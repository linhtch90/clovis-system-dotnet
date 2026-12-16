namespace Clovis.BatchProcessor.Jobs;

using Clovis.Outbox.Entities;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// Batch processor DbContext with job executions, partitions, staging, and settlements.
/// </summary>
public sealed class BatchDbContext : DbContext
{
    public DbSet<BatchJobExecution> JobExecutions => Set<BatchJobExecution>();
    public DbSet<BatchPartitionExecution> PartitionExecutions => Set<BatchPartitionExecution>();
    public DbSet<BatchStagingItem> StagingItems => Set<BatchStagingItem>();
    public DbSet<BatchDeadLetter> DeadLetters => Set<BatchDeadLetter>();
    public DbSet<TenantSettlement> TenantSettlements => Set<TenantSettlement>();
    public DbSet<OutboxEventEntity> OutboxEvents => Set<OutboxEventEntity>();
    public DbSet<OutboxDeadLetterEntity> OutboxDeadLetters => Set<OutboxDeadLetterEntity>();

    public BatchDbContext(DbContextOptions<BatchDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("public");

        modelBuilder.Entity<BatchJobExecution>(entity =>
        {
            entity.HasKey(e => e.ExecutionId);
            entity.HasIndex(e => e.JobName).HasDatabaseName("ix_batch_job_executions_job_name");
            entity.HasIndex(e => e.Status).HasDatabaseName("ix_batch_job_executions_status");
            entity.HasIndex(e => e.StartTime).HasDatabaseName("ix_batch_job_executions_start_time");
            entity.Property(e => e.Parameters).HasColumnType("jsonb");
        });

        modelBuilder.Entity<BatchPartitionExecution>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.ExecutionId).HasDatabaseName("ix_batch_partition_executions_execution_id");
            entity.HasIndex(e => new { e.ExecutionId, e.PartitionIndex }).HasDatabaseName("ix_batch_partition_executions_exec_part").IsUnique();
            entity.HasIndex(e => e.Status).HasDatabaseName("ix_batch_partition_executions_status");
            entity.Property(e => e.CheckpointData).HasColumnType("jsonb");
        });

        modelBuilder.Entity<BatchStagingItem>(entity =>
        {
            entity.HasKey(e => e.ItemSeq);
            entity.HasIndex(e => e.TenantId).HasDatabaseName("ix_batch_staging_items_tenant_id");
            entity.HasIndex(e => e.Status).HasDatabaseName("ix_batch_staging_items_status");
            entity.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_batch_staging_items_created_at");
            entity.Property(e => e.Payload).HasColumnType("jsonb");
        });

        modelBuilder.Entity<BatchDeadLetter>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.ExecutionId).HasDatabaseName("ix_batch_dead_letters_execution_id");
            entity.HasIndex(e => e.ItemSeq).HasDatabaseName("ix_batch_dead_letters_item_seq");
            entity.HasIndex(e => e.FailedAt).HasDatabaseName("ix_batch_dead_letters_failed_at");
            entity.Property(e => e.Payload).HasColumnType("jsonb");
        });

        modelBuilder.Entity<TenantSettlement>(entity =>
        {
            entity.HasKey(e => e.SettlementId);
            entity.HasIndex(e => new { e.TenantId, e.SettlementDate }).HasDatabaseName("ix_tenant_settlements_tenant_date").IsUnique();
            entity.HasIndex(e => e.Status).HasDatabaseName("ix_tenant_settlements_status");
            entity.HasIndex(e => e.SettlementDate).HasDatabaseName("ix_tenant_settlements_date");
            entity.Property(e => e.TotalVolume).HasPrecision(19, 4);
            entity.Property(e => e.TotalFees).HasPrecision(19, 4);
            entity.Property(e => e.NetSettlementAmount).HasPrecision(19, 4);
            entity.Property(e => e.ExpectedVolume).HasPrecision(19, 4);
            entity.Property(e => e.Discrepancy).HasPrecision(19, 4);
        });

        modelBuilder.Entity<OutboxEventEntity>(entity =>
        {
            entity.HasIndex(e => new { e.PublishedAt, e.CreatedAt })
                .HasDatabaseName("ix_outbox_events_published_created")
                .HasFilter("published_at IS NULL");
            entity.HasIndex(e => e.TenantId).HasDatabaseName("ix_outbox_events_tenant_id");
            entity.Property(e => e.Payload).HasColumnType("jsonb");
        });

        modelBuilder.Entity<OutboxDeadLetterEntity>(entity =>
        {
            entity.HasIndex(e => e.OriginalEventId).HasDatabaseName("ix_outbox_dlq_original_event_id").IsUnique();
            entity.Property(e => e.Payload).HasColumnType("jsonb");
        });
    }
}