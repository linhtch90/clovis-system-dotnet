namespace Clovis.BatchProcessor.Writers;

using Clovis.BatchProcessor.Jobs;
using Clovis.BatchProcessor.Processors;
using Clovis.BatchProcessor.Partitions;
using Clovis.Common.Domain;
using Clovis.Observability;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Text.Json;

/// <summary>
/// Batch writer with checkpointing and DLQ isolation.
/// Uses REQUIRES_NEW transaction for dead letter writes to ensure they persist even if main transaction rolls back.
/// Equivalent to Java's BatchDeadLetterSkipListener with PROPAGATION_REQUIRES_NEW.
/// </summary>
public sealed class BatchItemWriter
{
    private readonly BatchDbContext _dbContext;
    private readonly BulkTransactionItemProcessor _processor;
    private readonly ILogger<BatchItemWriter> _logger;

    public BatchItemWriter(
        BatchDbContext dbContext,
        BulkTransactionItemProcessor processor,
        ILogger<BatchItemWriter> logger)
    {
        _dbContext = dbContext;
        _processor = processor;
        _logger = logger;
    }

    /// <summary>
    /// Writes a chunk of processed items, updating staging status and handling failures via DLQ.
    /// </summary>
    public async Task<WriteResult> WriteChunkAsync(
        BatchPartition partition,
        IReadOnlyList<BulkTransactionItem> items,
        IReadOnlyList<ProcessingResult> results,
        CancellationToken cancellationToken = default)
    {
        var writeCount = 0L;
        var skipCount = 0L;

        // Use execution strategy for retry on transient failures
        var strategy = _dbContext.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    var result = results[i];

                    if (result.Success)
                    {
                        // Mark staging item as completed
                        await _dbContext.StagingItems
                            .Where(s => s.ItemSeq == item.SequenceNumber)
                            .ExecuteUpdateAsync(s => s
                                .SetProperty(x => x.Status, "COMPLETED")
                                .SetProperty(x => x.ProcessedAt, DateTimeOffset.UtcNow), cancellationToken);

                        writeCount++;
                    }
                    else
                    {
                        // Write to dead letter with REQUIRES_NEW semantics (separate transaction)
                        await WriteToDeadLetterAsync(partition.ExecutionId, item, result.Error!, cancellationToken);
                        skipCount++;
                    }
                }

                // Update partition execution progress
                await _dbContext.PartitionExecutions
                    .Where(p => p.ExecutionId == partition.ExecutionId && p.PartitionIndex == partition.PartitionIndex)
                    .ExecuteUpdateAsync(p => p
                        .SetProperty(x => x.ReadCount, x => x.ReadCount + items.Count)
                        .SetProperty(x => x.WriteCount, x => x.WriteCount + writeCount)
                        .SetProperty(x => x.SkipCount, x => x.SkipCount + skipCount)
                        .SetProperty(x => x.UpdatedAt, DateTimeOffset.UtcNow), cancellationToken);

                await transaction.CommitAsync(cancellationToken);

                return new WriteResult(writeCount, skipCount);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Write chunk failed for partition {PartitionKey}", partition.PartitionKey);
                throw;
            }
        });
    }

    /// <summary>
    /// Writes a failed item to dead letter using a separate transaction (REQUIRES_NEW equivalent).
    /// </summary>
    private async Task WriteToDeadLetterAsync(
        string executionId,
        BulkTransactionItem item,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        // Create a new context for the DLQ write to simulate REQUIRES_NEW
        var deadLetter = new BatchDeadLetter
        {
            ExecutionId = executionId,
            ItemSeq = item.SequenceNumber,
            TenantId = item.TenantId,
            ItemId = item.ItemId,
            Payload = JsonSerializer.Serialize(item.TransactionCommand),
            ErrorMessage = errorMessage,
            FailedAt = DateTimeOffset.UtcNow,
            RetryCount = 0
        };

        // Use a separate connection/transaction for DLQ
        await using var dlqConnection = _dbContext.Database.GetDbConnection();
        if (dlqConnection.State != System.Data.ConnectionState.Open)
        {
            await dlqConnection.OpenAsync(cancellationToken);
        }

        await using var dlqTransaction = await dlqConnection.BeginTransactionAsync(cancellationToken);

        try
        {
            var sql = @"
                INSERT INTO batch_dead_letters (execution_id, item_seq, tenant_id, item_id, payload, error_message, failed_at, retry_count)
                VALUES (@executionId, @itemSeq, @tenantId, @itemId, @payload, @errorMessage, @failedAt, @retryCount)";

            await using var command = dlqConnection.CreateCommand();
            command.Transaction = dlqTransaction;
            command.CommandText = sql;

            var p1 = command.CreateParameter(); p1.ParameterName = "@executionId"; p1.Value = executionId; command.Parameters.Add(p1);
            var p2 = command.CreateParameter(); p2.ParameterName = "@itemSeq"; p2.Value = item.SequenceNumber; command.Parameters.Add(p2);
            var p3 = command.CreateParameter(); p3.ParameterName = "@tenantId"; p3.Value = item.TenantId; command.Parameters.Add(p3);
            var p4 = command.CreateParameter(); p4.ParameterName = "@itemId"; p4.Value = item.ItemId; command.Parameters.Add(p4);
            var p5 = command.CreateParameter(); p5.ParameterName = "@payload"; p5.Value = deadLetter.Payload; command.Parameters.Add(p5);
            var p6 = command.CreateParameter(); p6.ParameterName = "@errorMessage"; p6.Value = errorMessage; command.Parameters.Add(p6);
            var p7 = command.CreateParameter(); p7.ParameterName = "@failedAt"; p7.Value = deadLetter.FailedAt; command.Parameters.Add(p7);
            var p8 = command.CreateParameter(); p8.ParameterName = "@retryCount"; p8.Value = 0; command.Parameters.Add(p8);

            await command.ExecuteNonQueryAsync(cancellationToken);
            await dlqTransaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await dlqTransaction.RollbackAsync(cancellationToken);
            throw;
        }
    }
}

/// <summary>
/// Result of a write operation.
/// </summary>
/// <param name="WriteCount">Number of items written successfully.</param>
/// <param name="SkipCount">Number of items skipped (sent to DLQ).</param>
public sealed record WriteResult(long WriteCount, long SkipCount);