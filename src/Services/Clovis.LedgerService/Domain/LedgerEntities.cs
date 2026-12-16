using Clovis.Common.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Clovis.LedgerService.Domain;

/// <summary>
/// Account balance entity with optimistic locking.
/// </summary>
[Table("account_balances", Schema = "public")]
public sealed class AccountBalance
{
    [Key]
    [Column("account_id")]
    [MaxLength(64)]
    public string AccountId { get; set; } = string.Empty;

    [Column("tenant_id")]
    [MaxLength(64)]
    public string TenantId { get; set; } = string.Empty;

    [Column("currency")]
    [MaxLength(3)]
    public string Currency { get; set; } = "USD";

    [Column("available_balance", TypeName = "numeric(19,4)")]
    public decimal AvailableBalance { get; set; } = 0;

    [Column("pending_balance", TypeName = "numeric(19,4)")]
    public decimal PendingBalance { get; set; } = 0;

    [Column("version")]
    [Timestamp]
    public byte[]? Version { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [Column("updated_at")]
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Immutable ledger entry entity.
/// </summary>
[Table("ledger_entries", Schema = "public")]
public sealed class LedgerEntry
{
    [Key]
    [Column("entry_id")]
    [MaxLength(64)]
    public string EntryId { get; set; } = string.Empty;

    [Column("transaction_id")]
    [MaxLength(64)]
    public string TransactionId { get; set; } = string.Empty;

    [Column("account_id")]
    [MaxLength(64)]
    public string AccountId { get; set; } = string.Empty;

    [Column("counterparty_id")]
    [MaxLength(64)]
    public string CounterpartyId { get; set; } = string.Empty;

    [Column("amount", TypeName = "numeric(19,4)")]
    public decimal Amount { get; set; }

    [Column("currency")]
    [MaxLength(3)]
    public string Currency { get; set; } = string.Empty;

    [Column("entry_type")]
    public LedgerEntryType EntryType { get; set; }

    [Column("balance_after", TypeName = "numeric(19,4)")]
    public decimal BalanceAfter { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [Column("metadata", TypeName = "jsonb")]
    public string? Metadata { get; set; }
}