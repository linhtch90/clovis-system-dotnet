namespace Clovis.BatchProcessor.Partitions;

using Clovis.BatchProcessor.Configuration;
using Clovis.BatchProcessor.Jobs;
using Clovis.Common.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

/// <summary>
/// Partitioner that divides staging items into ranges for parallel processing.
/// Equivalent to Java's BucketRangePartitioner.
/// </summary>
public sealed class BucketRangePartitioner
{
    private readonly BatchDbContext _dbContext;
    private readonly BatchProcessorOptions _options;
    private readonly ILogger<BucketRangePartitioner> _logger;

    public BucketRangePartitioner(
        BatchDbContext dbContext,
        IOptions<BatchProcessorOptions> options,
        ILogger<BucketRangePartitioner> logger)
    {
        _dbContext = dbContext;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Creates partitions for a batch job based on staging item sequence ranges.
    /// </summary>
    public async Task<IReadOnlyList<BatchPartition>> CreatePartitionsAsync(
        string executionId,
        string jobName,
        CancellationToken cancellationToken = default)
    {
        var partitionCount = _options.Partitions.DefaultPartitionCount;
        var chunkSize = _options.Partitions.ChunkSize;

        // Get min and max sequence for pending items
        var range = await _dbContext.StagingItems
            .Where(i => i.Status == "PENDING")
            .Select(i => new { i.ItemSeq })
            .OrderBy(i => i.ItemSeq)
            .FirstOrDefaultAsync(cancellationToken);

        if (range == null)
        {
            _logger.LogInformation("No pending items to partition for execution {ExecutionId}", executionId);
            return [];
        }

        var minSeq = range.ItemSeq;
        var maxSeq = await _dbContext.StagingItems
            .Where(i => i.Status == "PENDING")
            .MaxAsync(i => i.ItemSeq, cancellationToken);

        var totalItems = maxSeq - minSeq + 1;
        var itemsPerPartition = Math.Max(1, (long)Math.Ceiling((double)totalItems / partitionCount));

        var partitions = new List<BatchPartition>();

        for (int i = 0; i < partitionCount; i++)
        {
            var startSeq = minSeq + (long)i * itemsPerPartition;
            var endSeq = i == partitionCount - 1 ? maxSeq : startSeq + itemsPerPartition - 1;

            if (startSeq > maxSeq) break;

            var partition = new BatchPartition
            {
                ExecutionId = executionId,
                PartitionIndex = i,
                PartitionKey = $"{jobName}-{executionId}-{i}",
                StartSequence = startSeq,
                EndSequence = endSeq,
                ChunkSize = chunkSize
            };

            partitions.Add(partition);

            // Persist partition execution record
            var partitionExecution = new BatchPartitionExecution
            {
                ExecutionId = executionId,
                PartitionIndex = i,
                PartitionKey = partition.PartitionKey,
                Status = "CREATED",
                StartTime = DateTimeOffset.UtcNow
            };

            _dbContext.PartitionExecutions.Add(partitionExecution);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Created {Count} partitions for execution {ExecutionId}: range [{MinSeq}-{MaxSeq}], items per partition ~{ItemsPerPartition}",
            partitions.Count, executionId, minSeq, maxSeq, itemsPerPartition);

        return partitions;
    }
}

/// <summary>
/// Represents a batch partition with sequence range.
/// </summary>
public sealed record BatchPartition(
    string ExecutionId,
    int PartitionIndex,
    string PartitionKey,
    long StartSequence,
    long EndSequence,
    int ChunkSize)
{
    public long EstimatedItemCount => EndSequence - StartSequence + 1;
}