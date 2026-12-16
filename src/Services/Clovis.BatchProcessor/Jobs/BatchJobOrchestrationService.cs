namespace Clovis.BatchProcessor.Jobs;

using Clovis.BatchProcessor.Configuration;
using Clovis.BatchProcessor.Partitions;
using Clovis.BatchProcessor.Processors;
using Clovis.BatchProcessor.Readers;
using Clovis.BatchProcessor.Writers;
using Clovis.Common.Domain;
using Clovis.Observability;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Text.Json;

/// <summary>
/// Orchestrates batch job execution with partitioned parallel processing.
/// Equivalent to Java's ArielBatchJobsConfig with Spring Batch 6.
/// </summary>
public sealed class BatchJobOrchestrationService
{
    private readonly BatchDbContext _dbContext;
    private readonly BucketRangePartitioner _partitioner;
    private readonly KeysetStagingItemReader<BulkTransactionItem> _reader;
    private readonly BulkTransactionItemProcessor _processor;
    private readonly BatchItemWriter _writer;
    private readonly BatchProcessorOptions _options;
    private readonly ILogger<BatchJobOrchestrationService> _logger;

    public BatchJobOrchestrationService(
        BatchDbContext dbContext,
        BucketRangePartitioner partitioner,
        BulkTransactionItemProcessor processor,
        BatchItemWriter writer,
        IOptions<BatchProcessorOptions> options,
        ILogger<BatchJobOrchestrationService> logger)
    {
        _dbContext = dbContext;
        _partitioner = partitioner;
        _processor = processor;
        _writer = writer;
        _options = options.Value;
        _logger = logger;

        _reader = new KeysetStagingItemReader<BulkTransactionItem>(
            dbContext,
            new BatchPartition("", 0, "", 0, 0, _options.Partitions.ChunkSize),
            json => JsonSerializer.Deserialize<BulkTransactionItem>(json)!,
            logger);
    }

    /// <summary>
    /// Launches the bulk transaction ingestion job.
    /// </summary>
    public async Task<BatchJobExecutionDto> LaunchBulkIngestionJobAsync(
        BatchJobLaunchRequest request,
        CancellationToken cancellationToken = default)
    {
        var executionId = Guid.NewGuid().ToString("N");
        var jobName = "bulkTransactionIngestionJob";

        _logger.LogInformation("Starting bulk ingestion job: ExecutionId={ExecutionId}", executionId);

        var execution = new BatchJobExecution
        {
            ExecutionId = executionId,
            JobName = jobName,
            Status = "STARTING",
            StartTime = DateTimeOffset.UtcNow,
            Parameters = JsonSerializer.Serialize(request.Parameters)
        };

        _dbContext.JobExecutions.Add(execution);
        await _dbContext.SaveChangesAsync(cancellationToken);

        try
        {
            execution.Status = "RUNNING";
            await _dbContext.SaveChangesAsync(cancellationToken);

            // Create partitions
            var partitions = await _partitioner.CreatePartitionsAsync(executionId, jobName, cancellationToken);

            if (partitions.Count == 0)
            {
                execution.Status = "COMPLETED";
                execution.EndTime = DateTimeOffset.UtcNow;
                await _dbContext.SaveChangesAsync(cancellationToken);
                return MapToDto(execution);
            }

            // Process partitions in parallel
            var partitionTasks = partitions.Select(p => ProcessPartitionAsync(p, cancellationToken));
            var results = await Task.WhenAll(partitionTasks);

            var totalRead = results.Sum(r => r.ReadCount);
            var totalWritten = results.Sum(r => r.WriteCount);
            var totalSkipped = results.Sum(r => r.SkipCount);

            execution.ReadCount = totalRead;
            execution.WriteCount = totalWritten;
            execution.SkipCount = totalSkipped;
            execution.Status = "COMPLETED";
            execution.EndTime = DateTimeOffset.UtcNow;

            await _dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Bulk ingestion job completed: ExecutionId={ExecutionId} Read={Read} Written={Written} Skipped={Skipped}",
                executionId, totalRead, totalWritten, totalSkipped);

            return MapToDto(execution);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Bulk ingestion job failed: ExecutionId={ExecutionId}", executionId);

            execution.Status = "FAILED";
            execution.EndTime = DateTimeOffset.UtcNow;
            execution.ErrorMessage = ex.Message;
            await _dbContext.SaveChangesAsync(cancellationToken);

            return MapToDto(execution);
        }
    }

    /// <summary>
    /// Launches the EOD settlement reconciliation job.
    /// </summary>
    public async Task<BatchJobExecutionDto> LaunchEodSettlementJobAsync(
        BatchJobLaunchRequest request,
        CancellationToken cancellationToken = default)
    {
        var executionId = Guid.NewGuid().ToString("N");
        var jobName = "dailySettlementReconciliationJob";
        var settlementDate = DateOnly.Parse(request.Parameters.GetValueOrDefault("settlementDate", DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)).ToString()));

        _logger.LogInformation("Starting EOD settlement job: ExecutionId={ExecutionId} Date={Date}", executionId, settlementDate);

        var execution = new BatchJobExecution
        {
            ExecutionId = executionId,
            JobName = jobName,
            Status = "STARTING",
            StartTime = DateTimeOffset.UtcNow,
            Parameters = JsonSerializer.Serialize(request.Parameters)
        };

        _dbContext.JobExecutions.Add(execution);
        await _dbContext.SaveChangesAsync(cancellationToken);

        try
        {
            execution.Status = "RUNNING";
            await _dbContext.SaveChangesAsync(cancellationToken);

            // Get all tenants with transactions on settlement date
            var tenants = await GetTenantsWithTransactionsAsync(settlementDate, cancellationToken);

            // Process each tenant's settlement in parallel (with degree of parallelism)
            var semaphore = new SemaphoreSlim(_options.Jobs.EodSettlement.MaxDegreeOfParallelism);
            var settlementTasks = tenants.Select(async tenant =>
            {
                await semaphore.WaitAsync(cancellationToken);
                try
                {
                    return await ProcessTenantSettlementAsync(tenant, settlementDate, executionId, cancellationToken);
                }
                finally
                {
                    semaphore.Release();
                }
            });

            var settlements = await Task.WhenAll(settlementTasks);

            var totalRead = settlements.Sum(s => s.TotalTransactions);
            var totalWritten = settlements.Count(s => s.Status == "RECONCILED");

            execution.ReadCount = totalRead;
            execution.WriteCount = totalWritten;
            execution.Status = "COMPLETED";
            execution.EndTime = DateTimeOffset.UtcNow;

            await _dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "EOD settlement job completed: ExecutionId={ExecutionId} Tenants={Count} Reconciled={Reconciled}",
                executionId, tenants.Count, totalWritten);

            return MapToDto(execution);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "EOD settlement job failed: ExecutionId={ExecutionId}", executionId);

            execution.Status = "FAILED";
            execution.EndTime = DateTimeOffset.UtcNow;
            execution.ErrorMessage = ex.Message;
            await _dbContext.SaveChangesAsync(cancellationToken);

            return MapToDto(execution);
        }
    }

    /// <summary>
    /// Launches the outbox housekeeping job.
    /// </summary>
    public async Task<BatchJobExecutionDto> LaunchOutboxHousekeepingJobAsync(
        BatchJobLaunchRequest request,
        CancellationToken cancellationToken = default)
    {
        var executionId = Guid.NewGuid().ToString("N");
        var jobName = "outboxHousekeepingJob";

        _logger.LogInformation("Starting outbox housekeeping job: ExecutionId={ExecutionId}", executionId);

        var execution = new BatchJobExecution
        {
            ExecutionId = executionId,
            JobName = jobName,
            Status = "STARTING",
            StartTime = DateTimeOffset.UtcNow,
            Parameters = JsonSerializer.Serialize(request.Parameters)
        };

        _dbContext.JobExecutions.Add(execution);
        await _dbContext.SaveChangesAsync(cancellationToken);

        try
        {
            execution.Status = "RUNNING";
            await _dbContext.SaveChangesAsync(cancellationToken);

            var cutoffDate = DateTimeOffset.UtcNow.Subtract(_options.Jobs.OutboxHousekeeping.RetentionPeriod);

            var deletedCount = await _dbContext.OutboxEvents
                .Where(e => e.PublishedAt != null && e.PublishedAt < cutoffDate)
                .ExecuteDeleteAsync(cancellationToken);

            execution.ReadCount = deletedCount;
            execution.WriteCount = 0;
            execution.Status = "COMPLETED";
            execution.EndTime = DateTimeOffset.UtcNow;

            await _dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Outbox housekeeping job completed: ExecutionId={ExecutionId} Deleted={Count}",
                executionId, deletedCount);

            return MapToDto(execution);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Outbox housekeeping job failed: ExecutionId={ExecutionId}", executionId);

            execution.Status = "FAILED";
            execution.EndTime = DateTimeOffset.UtcNow;
            execution.ErrorMessage = ex.Message;
            await _dbContext.SaveChangesAsync(cancellationToken);

            return MapToDto(execution);
        }
    }

    private async Task<PartitionResult> ProcessPartitionAsync(
        BatchPartition partition,
        CancellationToken cancellationToken)
    {
        var reader = new KeysetStagingItemReader<BulkTransactionItem>(
            _dbContext,
            partition,
            json => JsonSerializer.Deserialize<BulkTransactionItem>(json)!,
            _logger);

        var readCount = 0L;
        var writeCount = 0L;
        var skipCount = 0L;

        while (true)
        {
            var items = await reader.ReadChunkAsync(cancellationToken);
            if (items.Count == 0) break;

            readCount += items.Count;

            // Process items in parallel within partition
            var processTasks = items.Select(item => _processor.ProcessAsync(item, cancellationToken));
            var results = await Task.WhenAll(processTasks);

            var writeResult = await _writer.WriteChunkAsync(partition, items, results, cancellationToken);
            writeCount += writeResult.WriteCount;
            skipCount += writeResult.SkipCount;

            // Update partition checkpoint
            var checkpoint = reader.GetCheckpoint();
            await UpdatePartitionCheckpointAsync(partition, checkpoint, cancellationToken);
        }

        // Mark partition complete
        await _dbContext.PartitionExecutions
            .Where(p => p.ExecutionId == partition.ExecutionId && p.PartitionIndex == partition.PartitionIndex)
            .ExecuteUpdateAsync(p => p
                .SetProperty(x => x.Status, "COMPLETED")
                .SetProperty(x => x.EndTime, DateTimeOffset.UtcNow)
                .SetProperty(x => x.ReadCount, readCount)
                .SetProperty(x => x.WriteCount, writeCount)
                .SetProperty(x => x.SkipCount, skipCount), cancellationToken);

        return new PartitionResult(readCount, writeCount, skipCount);
    }

    private async Task UpdatePartitionCheckpointAsync(
        BatchPartition partition,
        CheckpointState checkpoint,
        CancellationToken cancellationToken)
    {
        await _dbContext.PartitionExecutions
            .Where(p => p.ExecutionId == partition.ExecutionId && p.PartitionIndex == partition.PartitionIndex)
            .ExecuteUpdateAsync(p => p
                .SetProperty(x => x.CheckpointData, checkpoint.ToJson())
                .SetProperty(x => x.UpdatedAt, DateTimeOffset.UtcNow), cancellationToken);
    }

    private async Task<List<string>> GetTenantsWithTransactionsAsync(
        DateOnly settlementDate,
        CancellationToken cancellationToken)
    {
        // Query from ledger_entries for the settlement date
        var startOfDay = settlementDate.ToDateTime(TimeOnly.MinValue);
        var endOfDay = settlementDate.ToDateTime(TimeOnly.MaxValue);

        return await _dbContext.Database.SqlQueryRaw<string>(
            $@"SELECT DISTINCT tenant_id FROM outbox_events 
               WHERE created_at >= {{0}} AND created_at <= {{1}} AND published_at IS NOT NULL",
            startOfDay, endOfDay)
            .ToListAsync(cancellationToken);
    }

    private async Task<TenantSettlement> ProcessTenantSettlementAsync(
        string tenantId,
        DateOnly settlementDate,
        string executionId,
        CancellationToken cancellationToken)
    {
        // Calculate settlement from ledger/outbox data
        var startOfDay = settlementDate.ToDateTime(TimeOnly.MinValue);
        var endOfDay = settlementDate.ToDateTime(TimeOnly.MaxValue);

        var transactions = await _dbContext.Database.SqlQueryRaw<TransactionSummary>(
            $@"SELECT 
                COUNT(*) as total_transactions,
                SUM((payload->>'amount')::numeric) as total_volume,
                SUM(CASE WHEN (payload->>'entry_type') = 'Fee' THEN (payload->>'amount')::numeric ELSE 0 END) as total_fees
               FROM outbox_events 
               WHERE tenant_id = {{0}} 
                 AND created_at >= {{1}} 
                 AND created_at <= {{2}} 
                 AND published_at IS NOT NULL",
            tenantId, startOfDay, endOfDay)
            .FirstOrDefaultAsync(cancellationToken);

        var settlement = new TenantSettlement
        {
            SettlementId = Guid.NewGuid().ToString("N"),
            TenantId = tenantId,
            SettlementDate = settlementDate,
            TotalTransactions = transactions?.TotalTransactions ?? 0,
            TotalVolume = transactions?.TotalVolume ?? 0,
            TotalFees = transactions?.TotalFees ?? 0,
            NetSettlementAmount = (transactions?.TotalVolume ?? 0) - (transactions?.TotalFees ?? 0),
            ExpectedVolume = transactions?.TotalVolume ?? 0, // Would come from external source
            Status = "RECONCILED",
            ReconciledAt = DateTimeOffset.UtcNow
        };

        settlement.Discrepancy = settlement.ExpectedVolume - settlement.NetSettlementAmount;

        _dbContext.TenantSettlements.Add(settlement);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return settlement;
    }

    private BatchJobExecutionDto MapToDto(BatchJobExecution execution)
    {
        return new BatchJobExecutionDto(
            execution.ExecutionId,
            execution.JobName,
            Enum.Parse<BatchExecutionStatus>(execution.Status, true),
            execution.StartTime,
            execution.EndTime,
            execution.ReadCount,
            execution.WriteCount,
            execution.SkipCount,
            execution.ErrorMessage);
    }

    private sealed record PartitionResult(long ReadCount, long WriteCount, long SkipCount);
    private sealed record TransactionSummary(long TotalTransactions, decimal TotalVolume, decimal TotalFees);
}