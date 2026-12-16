namespace Clovis.Outbox.Entities;

using Microsoft.EntityFrameworkCore;

/// <summary>
/// DbContext for outbox entities.
/// </summary>
public sealed class OutboxDbContext : DbContext
{
    public DbSet<OutboxEventEntity> OutboxEvents => Set<OutboxEventEntity>();
    public DbSet<OutboxDeadLetterEntity> DeadLetters => Set<OutboxDeadLetterEntity>();

    public OutboxDbContext(DbContextOptions<OutboxDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("public");

        modelBuilder.Entity<OutboxEventEntity>(entity =>
        {
            entity.HasIndex(e => new { e.PublishedAt, e.CreatedAt })
                .HasDatabaseName("ix_outbox_events_published_created")
                .HasFilter("published_at IS NULL");

            entity.HasIndex(e => e.TenantId)
                .HasDatabaseName("ix_outbox_events_tenant_id");

            entity.HasIndex(e => e.CorrelationId)
                .HasDatabaseName("ix_outbox_events_correlation_id");

            entity.HasIndex(e => e.IdempotencyKey)
                .HasDatabaseName("ix_outbox_events_idempotency_key")
                .HasFilter("idempotency_key IS NOT NULL");

            entity.Property(e => e.Payload).HasColumnType("jsonb");
        });

        modelBuilder.Entity<OutboxDeadLetterEntity>(entity =>
        {
            entity.HasIndex(e => e.OriginalEventId)
                .HasDatabaseName("ix_outbox_dlq_original_event_id")
                .IsUnique();

            entity.HasIndex(e => e.FailedAt)
                .HasDatabaseName("ix_outbox_dlq_failed_at");

            entity.Property(e => e.Payload).HasColumnType("jsonb");
        });
    }
}