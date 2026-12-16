namespace Clovis.Outbox.Entities;

using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

/// <summary>
/// Outbox event entity for transactional outbox pattern.
/// </summary>
[Table("outbox_events", Schema = "public")]
public sealed class OutboxEventEntity
{
    [Key]
    [Column("id")]
    public Guid Id { get; init; } = Guid.NewGuid();

    [Required]
    [MaxLength(256)]
    [Column("event_type")]
    public string EventType { get; init; } = string.Empty;

    [Required]
    [Column("payload", TypeName = "jsonb")]
    public string Payload { get; init; } = string.Empty;

    [Required]
    [MaxLength(64)]
    [Column("tenant_id")]
    public string TenantId { get; init; } = string.Empty;

    [MaxLength(64)]
    [Column("correlation_id")]
    public string? CorrelationId { get; init; }

    [MaxLength(64)]
    [Column("idempotency_key")]
    public string? IdempotencyKey { get; init; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    [Column("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [Column("retry_count")]
    public int RetryCount { get; set; } = 0;

    [MaxLength(512)]
    [Column("last_error")]
    public string? LastError { get; set; }

    [Column("partition_key")]
    public string? PartitionKey { get; init; }

    [Timestamp]
    [Column("version")]
    public byte[]? Version { get; set; }
}

/// <summary>
/// Dead letter entity for failed outbox events.
/// </summary>
[Table("outbox_dead_letters", Schema = "public")]
public sealed class OutboxDeadLetterEntity
{
    [Key]
    [Column("id")]
    public Guid Id { get; init; } = Guid.NewGuid();

    [Required]
    [Column("original_event_id")]
    public Guid OriginalEventId { get; init; }

    [Required]
    [MaxLength(256)]
    [Column("event_type")]
    public string EventType { get; init; } = string.Empty;

    [Required]
    [Column("payload", TypeName = "jsonb")]
    public string Payload { get; init; } = string.Empty;

    [Required]
    [MaxLength(64)]
    [Column("tenant_id")]
    public string TenantId { get; init; } = string.Empty;

    [Column("failed_at")]
    public DateTimeOffset FailedAt { get; init; } = DateTimeOffset.UtcNow;

    [Column("error_message", TypeName = "text")]
    public string ErrorMessage { get; init; } = string.Empty;

    [Column("retry_count")]
    public int RetryCount { get; init; }
}