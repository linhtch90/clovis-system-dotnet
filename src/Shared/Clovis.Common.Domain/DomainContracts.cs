namespace Clovis.Common.Domain;

/// <summary>
/// Represents the unique identifier for idempotency protection.
/// </summary>
/// <param name="Value">The idempotency key value.</param>
public readonly record struct IdempotencyKey(string Value)
{
    public static implicit operator string(IdempotencyKey key) => key.Value;
    public static implicit operator IdempotencyKey(string value) => new(value);
    public override string ToString() => Value;
}

/// <summary>
/// Correlation and tenant context propagated through the request pipeline.
/// </summary>
/// <param name="CorrelationId">Unique request correlation identifier.</param>
/// <param name="TenantId">Tenant identifier for multi-tenancy.</param>
/// <param name="IdempotencyKey">Optional idempotency key for deduplication.</param>
/// <param name="UserId">Optional user identifier.</param>
public sealed record RequestContext(
    string CorrelationId,
    string TenantId,
    IdempotencyKey? IdempotencyKey = null,
    string? UserId = null)
{
    public static RequestContext Empty => new(string.Empty, string.Empty);
}

/// <summary>
/// Thread-safe ambient context holder using AsyncLocal for async flow propagation.
/// </summary>
public static class RequestContextHolder
{
    private static readonly AsyncLocal<RequestContext?> _current = new();

    /// <summary>
    /// Gets the current request context for the async flow.
    /// </summary>
    public static RequestContext Current => _current.Value ?? RequestContext.Empty;

    /// <summary>
    /// Sets the current request context for the async flow.
    /// </summary>
    public static void Set(RequestContext context) => _current.Value = context;

    /// <summary>
    /// Clears the current request context.
    /// </summary>
    public static void Clear() => _current.Value = null;

    /// <summary>
    /// Runs an action with a specific request context, restoring the previous context afterwards.
    /// </summary>
    public static T Run<T>(RequestContext context, Func<T> action)
    {
        var previous = _current.Value;
        _current.Value = context;
        try { return action(); }
        finally { _current.Value = previous; }
    }

    /// <summary>
    /// Runs an async action with a specific request context, restoring the previous context afterwards.
    /// </summary>
    public static async Task<T> RunAsync<T>(RequestContext context, Func<Task<T>> action)
    {
        var previous = _current.Value;
        _current.Value = context;
        try { return await action(); }
        finally { _current.Value = previous; }
    }
}

/// <summary>
/// Command to submit a financial transaction.
/// </summary>
/// <param name="AccountId">Source account identifier.</param>
/// <param name="CounterpartyId">Destination counterparty identifier.</param>
/// <param name="Amount">Transaction amount.</param>
/// <param name="Currency">ISO 4217 currency code.</param>
/// <param name="Region">Geographic region code.</param>
/// <param name="DeviceFingerprint">Device fingerprint for risk evaluation.</param>
/// <param name="Metadata">Additional metadata.</param>
public sealed record TransactionCommand(
    string AccountId,
    string CounterpartyId,
    decimal Amount,
    string Currency,
    string Region,
    string DeviceFingerprint,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <summary>
/// Receipt returned after transaction processing.
/// </summary>
/// <param name="TransactionId">Unique transaction identifier.</param>
/// <param name="CorrelationId">Request correlation identifier.</param>
/// <param name="TenantId">Tenant identifier.</param>
/// <param name="AccountId">Source account identifier.</param>
/// <param name="Amount">Transaction amount.</param>
/// <param name="Currency">ISO 4217 currency code.</param>
/// <param name="Status">Transaction processing status.</param>
/// <param name="RiskScore">Calculated risk score (0.0 - 1.0).</param>
/// <param name="IdempotentReplay">Whether this is an idempotent replay.</param>
/// <param name="ProcessingMillis">Processing time in milliseconds.</param>
/// <param name="ProcessedAt">Processing timestamp.</param>
public sealed record TransactionReceipt(
    string TransactionId,
    string CorrelationId,
    string TenantId,
    string AccountId,
    decimal Amount,
    string Currency,
    TransactionStatus Status,
    double RiskScore,
    bool IdempotentReplay,
    long ProcessingMillis,
    DateTimeOffset ProcessedAt);

/// <summary>
/// Transaction processing status.
/// </summary>
public enum TransactionStatus
{
    ApprovedAndCommitted = 1,
    RiskRejected = 2,
    DuplicateInFlight = 3,
    IdempotentReplay = 4,
    InsufficientFunds = 5,
    SystemError = 6
}

/// <summary>
/// Request for parallel risk evaluation.
/// </summary>
/// <param name="TransactionId">Transaction identifier.</param>
/// <param name="AccountId">Account identifier.</param>
/// <param name="Amount">Transaction amount.</param>
/// <param name="Currency">Currency code.</param>
/// <param name="Region">Region code.</param>
/// <param name="DeviceFingerprint">Device fingerprint.</param>
/// <param name="VelocityWindowSeconds">Velocity check window in seconds.</param>
public sealed record RiskEvaluationRequest(
    string TransactionId,
    string AccountId,
    decimal Amount,
    string Currency,
    string Region,
    string DeviceFingerprint,
    int VelocityWindowSeconds = 60);

/// <summary>
/// Sealed hierarchy for risk evaluation decisions.
/// </summary>
public abstract record RiskDecision
{
    public sealed record Approved(double Score, IReadOnlyList<string> Factors) : RiskDecision;
    public sealed record ManualReviewRequired(double Score, IReadOnlyList<string> Reasons) : RiskDecision;
    public sealed record Rejected(double Score, IReadOnlyList<string> Reasons) : RiskDecision;
}

/// <summary>
/// Ledger entry data transfer object.
/// </summary>
/// <param name="EntryId">Unique ledger entry identifier.</param>
/// <param name="TransactionId">Associated transaction identifier.</param>
/// <param name="AccountId">Account identifier.</param>
/// <param name="Amount">Entry amount (positive for credit, negative for debit).</param>
/// <param name="Currency">Currency code.</param>
/// <param name="EntryType">Type of ledger entry.</param>
/// <param name="BalanceAfter">Account balance after this entry.</param>
/// <param name="CreatedAt">Entry creation timestamp.</param>
public sealed record LedgerEntryDto(
    string EntryId,
    string TransactionId,
    string AccountId,
    decimal Amount,
    string Currency,
    LedgerEntryType EntryType,
    decimal BalanceAfter,
    DateTimeOffset CreatedAt);

/// <summary>
/// Ledger entry type.
/// </summary>
public enum LedgerEntryType
{
    Debit = 1,
    Credit = 2,
    Fee = 3,
    Adjustment = 4
}

/// <summary>
/// Validated transaction event for streaming.
/// </summary>
/// <param name="EventId">Unique event identifier.</param>
/// <param name="TransactionId">Transaction identifier.</param>
/// <param name="AccountId">Account identifier.</param>
/// <param name="CounterpartyId">Counterparty identifier.</param>
/// <param name="Amount">Transaction amount.</param>
/// <param name="Currency">Currency code.</param>
/// <param name="Region">Region code.</param>
/// <param name="RiskScore">Risk score.</param>
/// <param name="RiskDecision">Risk decision type.</param>
/// <param name="OccurredAt">Event occurrence timestamp.</param>
public sealed record ValidatedTransactionEvent(
    string TenantId,
    string EventId,
    string TransactionId,
    string AccountId,
    string CounterpartyId,
    decimal Amount,
    string Currency,
    string Region,
    double RiskScore,
    string RiskDecision,
    DateTimeOffset OccurredAt);

/// <summary>
/// Analytics summary for a tenant.
/// </summary>
/// <param name="TenantId">Tenant identifier.</param>
/// <param name="TotalTransactions">Total transaction count.</param>
/// <param name="TotalVolume">Total transaction volume.</param>
/// <param name="AverageRiskScore">Average risk score.</param>
/// <param name="P99RiskScore">99th percentile risk score.</param>
/// <param name="HighRiskCount">High risk transaction count.</param>
/// <param name="WindowStart">Window start timestamp.</param>
/// <param name="WindowEnd">Window end timestamp.</param>
public sealed record AnalyticsSummaryDto(
    string TenantId,
    long TotalTransactions,
    decimal TotalVolume,
    double AverageRiskScore,
    double P99RiskScore,
    long HighRiskCount,
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd);

/// <summary>
/// Bulk transaction item for batch processing.
/// </summary>
/// <param name="ItemId">Unique item identifier.</param>
/// <param name="TransactionCommand">Transaction command.</param>
/// <param name="SequenceNumber">Sequence number for ordering.</param>
/// <param name="TenantId">Tenant identifier.</param>
public sealed record BulkTransactionItem(
    string ItemId,
    TransactionCommand TransactionCommand,
    long SequenceNumber,
    string TenantId);

/// <summary>
/// Batch job launch request.
/// </summary>
/// <param name="JobName">Name of the job to launch.</param>
/// <param name="Parameters">Job parameters.</param>
/// <param name="RequestedBy">Requester identifier.</param>
public sealed record BatchJobLaunchRequest(
    string JobName,
    IReadOnlyDictionary<string, string> Parameters,
    string RequestedBy);

/// <summary>
/// Batch job execution status.
/// </summary>
/// <param name="ExecutionId">Execution identifier.</param>
/// <param name="JobName">Job name.</param>
/// <param name="Status">Execution status.</param>
/// <param name="StartTime">Start time.</param>
/// <param name="EndTime">End time (null if running).</param>
/// <param name="ReadCount">Items read.</param>
/// <param name="WriteCount">Items written.</param>
/// <param name="SkipCount">Items skipped.</param>
/// <param name="ErrorMessage">Error message if failed.</param>
public sealed record BatchJobExecutionDto(
    string ExecutionId,
    string JobName,
    BatchExecutionStatus Status,
    DateTimeOffset StartTime,
    DateTimeOffset? EndTime,
    long ReadCount,
    long WriteCount,
    long SkipCount,
    string? ErrorMessage);

/// <summary>
/// Batch execution status.
/// </summary>
public enum BatchExecutionStatus
{
    Starting = 1,
    Running = 2,
    Completed = 3,
    Failed = 4,
    Stopped = 5
}

/// <summary>
/// Tenant settlement summary for EOD reconciliation.
/// </summary>
/// <param name="TenantId">Tenant identifier.</param>
/// <param name="SettlementDate">Settlement date.</param>
/// <param name="TotalTransactions">Total transactions.</param>
/// <param name="TotalVolume">Total volume.</param>
/// <param name="TotalFees">Total fees.</param>
/// <param name="NetSettlementAmount">Net settlement amount.</param>
/// <param name="ReconciledAt">Reconciliation timestamp.</param>
/// <param name="Status">Settlement status.</param>
public sealed record TenantSettlementSummaryDto(
    string TenantId,
    DateOnly SettlementDate,
    long TotalTransactions,
    decimal TotalVolume,
    decimal TotalFees,
    decimal NetSettlementAmount,
    DateTimeOffset ReconciledAt,
    SettlementStatus Status);

/// <summary>
/// Settlement status.
/// </summary>
public enum SettlementStatus
{
    Pending = 1,
    Reconciling = 2,
    Reconciled = 3,
    Discrepancy = 4,
    Failed = 5
}