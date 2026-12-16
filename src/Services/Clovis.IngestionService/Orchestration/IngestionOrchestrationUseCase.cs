namespace Clovis.IngestionService.Orchestration;

using Clovis.Common.Domain;
using Clovis.Caching;
using Clovis.IngestionService.Configuration;
using Clovis.Observability;
using Clovis.Observability.Middleware;
using Clovis.Outbox;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Net.Http.Json;

/// <summary>
/// Orchestrates the fast-path transaction processing: idempotency → risk → ledger.
/// </summary>
public sealed class IngestionOrchestrationUseCase
{
    private readonly RedisIdempotencyService _idempotencyService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ITransactionalOutboxPublisher _outboxPublisher;
    private readonly IngestionOptions _options;
    private readonly ILogger<IngestionOrchestrationUseCase> _logger;

    public IngestionOrchestrationUseCase(
        RedisIdempotencyService idempotencyService,
        IHttpClientFactory httpClientFactory,
        ITransactionalOutboxPublisher outboxPublisher,
        IOptions<IngestionOptions> options,
        ILogger<IngestionOrchestrationUseCase> logger)
    {
        _idempotencyService = idempotencyService;
        _httpClientFactory = httpClientFactory;
        _outboxPublisher = outboxPublisher;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Processes a transaction command through the fast path.
    /// </summary>
    public async Task<TransactionReceipt> ExecuteAsync(
        TransactionCommand command,
        IdempotencyKey? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        var context = RequestContextHolder.Current;
        var correlationId = context.CorrelationId;
        var tenantId = context.TenantId;
        var effectiveIdempotencyKey = idempotencyKey ?? context.IdempotencyKey;

        using var activity = ActivitySourceProvider.Source.StartActivity("ingestion.execute", ActivityKind.Internal);
        activity?.SetTag("tenant_id", tenantId);
        activity?.SetTag("account_id", command.AccountId);
        activity?.SetTag("amount", command.Amount);

        if (effectiveIdempotencyKey.HasValue)
        {
            var (acquired, receiptJson) = await _idempotencyService.TryAcquireAsync(effectiveIdempotencyKey.Value);

            if (!acquired && receiptJson != null)
            {
                _logger.LogInformation("Idempotent replay: Key={Key} CorrelationId={CorrelationId}", effectiveIdempotencyKey.Value.Value, correlationId);
                var receipt = System.Text.Json.JsonSerializer.Deserialize<TransactionReceipt>(receiptJson!);
                return receipt! with { IdempotentReplay = true };
            }

            if (!acquired && receiptJson == null)
            {
                _logger.LogWarning("Duplicate in-flight: Key={Key} CorrelationId={CorrelationId}", effectiveIdempotencyKey.Value.Value, correlationId);
                throw new DuplicateInFlightException(effectiveIdempotencyKey.Value.Value);
            }
        }

        var riskDecision = await EvaluateRiskAsync(command, correlationId, tenantId, cancellationToken);

        if (riskDecision is RiskDecision.Rejected or RiskDecision.ManualReviewRequired)
        {
            var receipt = CreateReceipt(
                correlationId, tenantId, command,
                riskDecision is RiskDecision.Rejected ? TransactionStatus.RiskRejected : TransactionStatus.RiskRejected,
                GetRiskScore(riskDecision), true, 0);

            if (effectiveIdempotencyKey.HasValue)
            {
                await _idempotencyService.CompleteAsync(effectiveIdempotencyKey.Value, System.Text.Json.JsonSerializer.Serialize(receipt));
            }

            return receipt;
        }

        var ledgerResult = await CommitToLedgerAsync(command, correlationId, tenantId, cancellationToken);

        var finalReceipt = CreateReceipt(
            correlationId, tenantId, command,
            TransactionStatus.ApprovedAndCommitted,
            GetRiskScore(riskDecision), false, ledgerResult.ProcessingMillis);

        if (effectiveIdempotencyKey.HasValue)
        {
            await _idempotencyService.CompleteAsync(effectiveIdempotencyKey.Value, System.Text.Json.JsonSerializer.Serialize(finalReceipt));
        }

        await _outboxPublisher.PublishAsync(
            new ValidatedTransactionEvent(
                TenantId: tenantId,
                EventId: Guid.NewGuid().ToString("N"),
                TransactionId: finalReceipt.TransactionId,
                AccountId: command.AccountId,
                CounterpartyId: command.CounterpartyId,
                Amount: command.Amount,
                Currency: command.Currency,
                Region: command.Region,
                RiskScore: GetRiskScore(riskDecision),
                RiskDecision: riskDecision.GetType().Name.Replace("RiskDecision.", ""),
                OccurredAt: DateTimeOffset.UtcNow),
            "ValidatedTransactionEvent",
            tenantId,
            correlationId,
            effectiveIdempotencyKey,
            command.AccountId);

        return finalReceipt;
    }

    private async Task<RiskDecision> EvaluateRiskAsync(
        TransactionCommand command,
        string correlationId,
        string tenantId,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient("risk-engine");

        var request = new RiskEvaluationRequest(
            TransactionId: correlationId,
            AccountId: command.AccountId,
            Amount: command.Amount,
            Currency: command.Currency,
            Region: command.Region,
            DeviceFingerprint: command.DeviceFingerprint);

        var response = await client.PostAsJsonAsync("/api/v1/risk/evaluate", request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Risk engine error: {StatusCode} CorrelationId={CorrelationId}", response.StatusCode, correlationId);
            return new RiskDecision.ManualReviewRequired(0.5, ["Risk engine unavailable"]);
        }

        var decision = await response.Content.ReadFromJsonAsync<RiskDecision>(cancellationToken: cancellationToken);
        return decision!;
    }

    private async Task<LedgerCommitResult> CommitToLedgerAsync(
        TransactionCommand command,
        string correlationId,
        string tenantId,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient("ledger-service");

        var request = new
        {
            TransactionId = correlationId,
            AccountId = command.AccountId,
            CounterpartyId = command.CounterpartyId,
            Amount = command.Amount,
            Currency = command.Currency,
            Region = command.Region
        };

        var stopwatch = Stopwatch.StartNew();
        var response = await client.PostAsJsonAsync("/api/v1/ledger/entries", request, cancellationToken);
        stopwatch.Stop();

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogError("Ledger commit failed: {StatusCode} CorrelationId={CorrelationId}", response.StatusCode, correlationId);
            throw new InvalidOperationException($"Ledger commit failed: {response.StatusCode}");
        }

        return new LedgerCommitResult(stopwatch.ElapsedMilliseconds);
    }

    private static TransactionReceipt CreateReceipt(
        string correlationId,
        string tenantId,
        TransactionCommand command,
        TransactionStatus status,
        double riskScore,
        bool idempotentReplay,
        long processingMillis)
    {
        return new TransactionReceipt(
            TransactionId: correlationId,
            CorrelationId: correlationId,
            TenantId: tenantId,
            AccountId: command.AccountId,
            Amount: command.Amount,
            Currency: command.Currency,
            Status: status,
            RiskScore: riskScore,
            IdempotentReplay: idempotentReplay,
            ProcessingMillis: processingMillis,
            ProcessedAt: DateTimeOffset.UtcNow);
    }

    private static double GetRiskScore(RiskDecision decision) => decision switch
    {
        RiskDecision.Approved approved => approved.Score,
        RiskDecision.ManualReviewRequired manual => manual.Score,
        RiskDecision.Rejected rejected => rejected.Score,
        _ => 0.5
    };
}

/// <summary>
/// Result of ledger commit.
/// </summary>
/// <param name="ProcessingMillis">Processing time in milliseconds.</param>
public sealed record LedgerCommitResult(long ProcessingMillis);

/// <summary>
/// Exception thrown when a duplicate in-flight request is detected.
/// </summary>
public sealed class DuplicateInFlightException : Exception
{
    public string IdempotencyKey { get; }

    public DuplicateInFlightException(string idempotencyKey)
        : base($"Duplicate in-flight request for idempotency key: {idempotencyKey}")
    {
        IdempotencyKey = idempotencyKey;
    }
}