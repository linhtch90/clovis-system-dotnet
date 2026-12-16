namespace Clovis.BatchProcessor.Processors;

using Clovis.Common.Domain;
using Clovis.BatchProcessor.Jobs;
using Clovis.Observability;
using Clovis.Observability.Middleware;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

/// <summary>
/// Processor for bulk transaction items.
/// Equivalent to Java's BulkTransactionItemProcessor.
/// </summary>
public sealed class BulkTransactionItemProcessor
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<BulkTransactionItemProcessor> _logger;

    public BulkTransactionItemProcessor(
        IHttpClientFactory httpClientFactory,
        ILogger<BulkTransactionItemProcessor> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>
    /// Processes a single bulk transaction item by calling the ingestion service.
    /// </summary>
    public async Task<ProcessingResult> ProcessAsync(
        BulkTransactionItem item,
        CancellationToken cancellationToken = default)
    {
        var correlationId = item.TransactionCommand.Metadata?.GetValueOrDefault("correlationId") 
            ?? Guid.NewGuid().ToString("N")[..16];

        using var activity = ActivitySourceProvider.Source.StartActivity("batch.process_item", ActivityKind.Client);
        activity?.SetTag("item_id", item.ItemId);
        activity?.SetTag("tenant_id", item.TenantId);
        activity?.SetTag("sequence", item.SequenceNumber);

        try
        {
            var client = _httpClientFactory.CreateClient("ingestion-service");

            var request = new
            {
                item.TransactionCommand.AccountId,
                item.TransactionCommand.CounterpartyId,
                item.TransactionCommand.Amount,
                item.TransactionCommand.Currency,
                item.TransactionCommand.Region,
                item.TransactionCommand.DeviceFingerprint,
                item.TransactionCommand.Metadata
            };

            var response = await client.PostAsJsonAsync("/api/v1/transactions", request, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var receipt = await response.Content.ReadFromJsonAsync<TransactionReceipt>(cancellationToken: cancellationToken);
                return new ProcessingResult(true, receipt?.TransactionId, null);
            }

            if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                // Idempotent replay or duplicate in-flight - treat as success
                return new ProcessingResult(true, null, "Duplicate/Replay");
            }

            var error = await response.Content.ReadAsStringAsync(cancellationToken);
            return new ProcessingResult(false, null, $"HTTP {(int)response.StatusCode}: {error}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process item {ItemId} (seq {Sequence})", item.ItemId, item.SequenceNumber);
            return new ProcessingResult(false, null, ex.Message);
        }
    }
}

/// <summary>
/// Result of processing a batch item.
/// </summary>
/// <param name="Success">Whether processing succeeded.</param>
/// <param name="TransactionId">Transaction ID if successful.</param>
/// <param name="Error">Error message if failed.</param>
public sealed record ProcessingResult(
    bool Success,
    string? TransactionId,
    string? Error);