namespace Clovis.LedgerService.Persistence;

using Clovis.LedgerService.Domain;
using Clovis.Outbox.Entities;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// Ledger DbContext with account balances, ledger entries, and outbox.
/// </summary>
public sealed class LedgerDbContext : DbContext
{
    public DbSet<AccountBalance> AccountBalances => Set<AccountBalance>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<OutboxEventEntity> OutboxEvents => Set<OutboxEventEntity>();
    public DbSet<OutboxDeadLetterEntity> DeadLetters => Set<OutboxDeadLetterEntity>();

    public LedgerDbContext(DbContextOptions<LedgerDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("public");

        modelBuilder.Entity<AccountBalance>(entity =>
        {
            entity.HasKey(e => e.AccountId);
            entity.Property(e => e.AvailableBalance).HasPrecision(19, 4);
            entity.Property(e => e.PendingBalance).HasPrecision(19, 4);
            entity.Property(e => e.Version).IsRowVersion();
            entity.HasIndex(e => e.TenantId).HasDatabaseName("ix_account_balances_tenant_id");
        });

        modelBuilder.Entity<LedgerEntry>(entity =>
        {
            entity.HasKey(e => e.EntryId);
            entity.Property(e => e.Amount).HasPrecision(19, 4);
            entity.Property(e => e.BalanceAfter).HasPrecision(19, 4);
            entity.Property(e => e.Metadata).HasColumnType("jsonb");
            entity.HasIndex(e => e.TransactionId).HasDatabaseName("ix_ledger_entries_transaction_id");
            entity.HasIndex(e => e.AccountId).HasDatabaseName("ix_ledger_entries_account_id");
            entity.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_ledger_entries_created_at");
        });

        modelBuilder.Entity<OutboxEventEntity>(entity =>
        {
            entity.HasIndex(e => new { e.PublishedAt, e.CreatedAt })
                .HasDatabaseName("ix_outbox_events_published_created")
                .HasFilter("published_at IS NULL");
            entity.HasIndex(e => e.TenantId).HasDatabaseName("ix_outbox_events_tenant_id");
            entity.HasIndex(e => e.CorrelationId).HasDatabaseName("ix_outbox_events_correlation_id");
            entity.HasIndex(e => e.IdempotencyKey).HasDatabaseName("ix_outbox_events_idempotency_key")
                .HasFilter("idempotency_key IS NOT NULL");
            entity.Property(e => e.Payload).HasColumnType("jsonb");
        });

        modelBuilder.Entity<OutboxDeadLetterEntity>(entity =>
        {
            entity.HasIndex(e => e.OriginalEventId).HasDatabaseName("ix_outbox_dlq_original_event_id").IsUnique();
            entity.HasIndex(e => e.FailedAt).HasDatabaseName("ix_outbox_dlq_failed_at");
            entity.Property(e => e.Payload).HasColumnType("jsonb");
        });
    }
}