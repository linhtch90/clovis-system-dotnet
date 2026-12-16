namespace Clovis.BatchProcessor.Readers;

using Clovis.BatchProcessor.Jobs;
using Clovis.BatchProcessor.Partitions;
using Clovis.Common.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Text.Json;

/// <summary>
/// Keyset-based item reader for O(1) pagination.
/// Uses WHERE item_seq > :lastSeenSeq instead of OFFSET/LIMIT for consistent performance.
/// Equivalent to Java's KeysetStagingItemReader.
/// </summary>
/// <typeparam name="T">Item type to read.</typeparam>
public sealed class KeysetStagingItemReader<T> where T : class
{
    private readonly BatchDbContext _dbContext;
    private readonly BatchPartition _partition;
    private readonly Func<string, T> _deserializer;
    private readonly ILogger<KeysetStagingItemReader<T>> _logger;
    private long _currentSequence;
    private bool _exhausted;

    public KeysetStagingItemReader(
        BatchDbContext dbContext,
        BatchPartition partition,
        Func<string, T> deserializer,
        ILogger<KeysetStagingItemReader<T>> logger)
    {
        _dbContext = dbContext;
        _partition = partition;
        _deserializer = deserializer;
        _logger = logger;
        _currentSequence = partition.StartSequence - 1;
    }

    /// <summary>
    /// Reads the next chunk of items using keyset pagination.
    /// </summary>
    public async Task<IReadOnlyList<T>> ReadChunkAsync(CancellationToken cancellationToken = default)
    {
        if (_exhausted || _currentSequence >= _partition.EndSequence)
        {
            _exhausted = true;
            return [];
        }

        var nextSeq = _currentSequence + 1;
        var endSeq = Math.Min(nextSeq + _partition.ChunkSize - 1, _partition.EndSequence);

        var items = await _dbContext.StagingItems
            .Where(i => i.ItemSeq >= nextSeq && i.ItemSeq <= endSeq && i.Status == "PENDING")
            .OrderBy(i => i.ItemSeq)
            .Select(i => new { i.ItemSeq, i.Payload })
            .ToListAsync(cancellationToken);

        if (items.Count == 0)
        {
            // Check if we've reached the end
            var anyRemaining = await _dbContext.StagingItems
                .AnyAsync(i => i.ItemSeq > _currentSequence && i.ItemSeq <= _partition.EndSequence && i.Status == "PENDING", cancellationToken);

            if (!anyRemaining)
            {
                _exhausted = true;
            }
            return [];
        }

        var results = items.Select(item =>
        {
            _currentSequence = item.ItemSeq;
            return _deserializer(item.Payload);
        }).ToList();

        _logger.LogDebug(
            "Read {Count} items from partition {PartitionKey}: seq [{Start}-{End}]",
            results.Count, _partition.PartitionKey, nextSeq, _currentSequence);

        return results;
    }

    /// <summary>
    /// Gets the current checkpoint state for restartability.
    /// </summary>
    public CheckpointState GetCheckpoint()
    {
        return new CheckpointState
        {
            LastSequence = _currentSequence,
            Exhausted = _exhausted,
            PartitionKey = _partition.PartitionKey
        };
    }

    /// <summary>
    /// Restores reader state from checkpoint.
    /// </summary>
    public void RestoreCheckpoint(CheckpointState checkpoint)
    {
        _currentSequence = checkpoint.LastSequence;
        _exhausted = checkpoint.Exhausted;
    }
}

/// <summary>
/// Checkpoint state for partition restart.
/// </summary>
public sealed record CheckpointState(
    long LastSequence,
    bool Exhausted,
    string PartitionKey)
{
    public string ToJson() => JsonSerializer.Serialize(this);
    public static CheckpointState FromJson(string json) => JsonSerializer.Deserialize<CheckpointState>(json)!;
}