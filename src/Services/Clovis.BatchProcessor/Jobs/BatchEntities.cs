namespace Clovis.BatchProcessor.Jobs;

using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

/// <summary>
/// Batch job execution tracking entity.
/// </summary>
[Table("batch_job_executions", Schema = "public")]
public sealed class BatchJobExecution
{
    [Key]
    [Column("execution_id")]
    [MaxLength(64)]
    public string ExecutionId { get; set; } = string.Empty;

    [Column("job_name")]
    [MaxLength(128)]
    public string JobName { get; set; } = string.Empty;

    [Column("status")]
    [MaxLength(32)]
    public string Status { get; set; } = string.Empty;

    [Column("start_time")]
    public DateTimeOffset StartTime { get; set; }

    [Column("end_time")]
    public DateTimeOffset? EndTime { get; set; }

    [Column("read_count")]
    public long ReadCount { get; set; }

    [Column("write_count")]
    public long WriteCount { get; set; }

    [Column("skip_count")]
    public long SkipCount { get; set; }

    [Column("error_message", TypeName = "text")]
    public string? ErrorMessage { get; set; }

    [Column("parameters", TypeName = "jsonb")]
    public string? Parameters { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [Column("updated_at")]
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Batch partition execution tracking.
/// </summary>
[Table("batch_partition_executions", Schema = "public")]
public sealed class BatchPartitionExecution
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Column("execution_id")]
    [MaxLength(64)]
    public string ExecutionId { get; set; } = string.Empty;

    [Column("partition_index")]
    public int PartitionIndex { get; set; }

    [Column("partition_key")]
    [MaxLength(256)]
    public string PartitionKey { get; set; } = string.Empty;

    [Column("status")]
    [MaxLength(32)]
    public string Status { get; set; } = string.Empty;

    [Column("start_time")]
    public DateTimeOffset StartTime { get; set; }

    [Column("end_time")]
    public DateTimeOffset? EndTime { get; set; }

    [Column("read_count")]
    public long ReadCount { get; set; }

    [Column("write_count")]
    public long WriteCount { get; set; }

    [Column("skip_count")]
    public long SkipCount { get; set; }

    [Column("error_message", TypeName = "text")]
    public string? ErrorMessage { get; set; }

    [Column("checkpoint_data", TypeName = "jsonb")]
    public string? CheckpointData { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [Column("updated_at")]
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Staging item for bulk transaction ingestion.
/// </summary>
[Table("batch_staging_items", Schema = "public")]
public sealed class BatchStagingItem
{
    [Key]
    [Column("item_seq")]
    public long ItemSeq { get; set; }

    [Column("tenant_id")]
    [MaxLength(64)]
    public string TenantId { get; set; } = string.Empty;

    [Column("item_id")]
    [MaxLength(64)]
    public string ItemId { get; set; } = string.Empty;

    [Column("payload", TypeName = "jsonb")]
    public string Payload { get; set; } = string.Empty;

    [Column("status")]
    [MaxLength(32)]
    public string Status { get; set; } = "PENDING";

    [Column("retry_count")]
    public int RetryCount { get; set; } = 0;

    [Column("error_message", TypeName = "text")]
    public string? ErrorMessage { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [Column("processed_at")]
    public DateTimeOffset? ProcessedAt { get; set; }
}

/// <summary>
/// Dead letter for failed batch items.
/// </summary>
[Table("batch_dead_letters", Schema = "public")]
public sealed class BatchDeadLetter
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Column("execution_id")]
    [MaxLength(64)]
    public string ExecutionId { get; set; } = string.Empty;

    [Column("item_seq")]
    public long ItemSeq { get; set; }

    [Column("tenant_id")]
    [MaxLength(64)]
    public string TenantId { get; set; } = string.Empty;

    [Column("item_id")]
    [MaxLength(64)]
    public string ItemId { get; set; } = string.Empty;

    [Column("payload", TypeName = "jsonb")]
    public string Payload { get; set; } = string.Empty;

    [Column("error_message", TypeName = "text")]
    public string ErrorMessage { get; set; } = string.Empty;

    [Column("failed_at")]
    public DateTimeOffset FailedAt { get; set; } = DateTimeOffset.UtcNow;

    [Column("retry_count")]
    public int RetryCount { get; set; }
}

/// <summary>
/// Tenant settlement summary for EOD reconciliation.
/// </summary>
[Table("tenant_settlements", Schema = "public")]
public sealed class TenantSettlement
{
    [Key]
    [Column("settlement_id")]
    [MaxLength(64)]
    public string SettlementId { get; set; } = string.Empty;

    [Column("tenant_id")]
    [MaxLength(64)]
    public string TenantId { get; set; } = string.Empty;

    [Column("settlement_date")]
    public DateOnly SettlementDate { get; set; }

    [Column("total_transactions")]
    public long TotalTransactions { get; set; }

    [Column("total_volume", TypeName = "numeric(19,4)")]
    public decimal TotalVolume { get; set; }

    [Column("total_fees", TypeName = "numeric(19,4)")]
    public decimal TotalFees { get; set; }

    [Column("net_settlement_amount", TypeName = "numeric(19,4)")]
    public decimal NetSettlementAmount { get; set; }

    [Column("expected_volume", TypeName = "numeric(19,4)")]
    public decimal ExpectedVolume { get; set; }

    [Column("discrepancy", TypeName = "numeric(19,4)")]
    public decimal Discrepancy { get; set; }

    [Column("status")]
    [MaxLength(32)]
    public string Status { get; set; } = "PENDING";

    [Column("reconciled_at")]
    public DateTimeOffset? ReconciledAt { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [Column("updated_at")]
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}