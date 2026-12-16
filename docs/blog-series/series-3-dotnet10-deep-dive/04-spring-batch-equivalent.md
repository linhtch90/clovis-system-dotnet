---
title: "Part 4: Spring Batch 6 Equivalent — Virtual Thread Partitions + Keyset Seek"
series: "Series 3: .NET 10 & ASP.NET Core 10 Deep Dive"
tags: [.net10, spring-batch, batch-processing, keyset-seek, partitioning, hangfire]
date: 2026-05-07
---

## TL;DR

Replace Spring Batch 6 with .NET 10 primitives: `BucketRangePartitioner` for dynamic partitioning, `KeysetStagingItemReader<T>` for O(1) pagination, `Channel<T>` for backpressure, and Hangfire for scheduling.

## Spring Batch 6 → .NET 10 Mapping

| Spring Batch 6 | .NET 10 Equivalent |
|----------------|-------------------|
| `Job` / `Step` | `BatchJobOrchestrationService` + partition tasks |
| `Partitioner` | `BucketRangePartitioner` |
| `ItemReader<T>` | `KeysetStagingItemReader<T>` |
| `ItemProcessor<T>` | `BulkTransactionItemProcessor` |
| `ItemWriter<T>` | `BatchItemWriter` |
| `ExecutionContext` | `CheckpointState` (JSON) |
| `JobRepository` | `BatchDbContext` (EF Core) |
| `JobLauncher` | `BatchController` + Hangfire |
| `Chunk` | `ChunkSize` (1000 default) |
| `SkipListener` | DLQ with `REQUIRES_NEW` transaction |

## Partitioning — BucketRangePartitioner

```csharp
public sealed class BucketRangePartitioner
{
    public async Task<IReadOnlyList<BatchPartition>> CreatePartitionsAsync(
        string executionId, string jobName, CancellationToken ct)
    {
        var partitionCount = _options.Partitions.DefaultPartitionCount; // 8
        var chunkSize = _options.Partitions.ChunkSize; // 1000
        
        // Get sequence range of pending items
        var minSeq = await _dbContext.StagingItems
            .Where(i => i.Status == "PENDING")
            .MinAsync(i => i.ItemSeq, ct);
        
        var maxSeq = await _dbContext.StagingItems
            .Where(i => i.Status == "PENDING")
            .MaxAsync(i => i.ItemSeq, ct);
        
        var totalItems = maxSeq - minSeq + 1;
        var itemsPerPartition = (long)Math.Ceiling((double)totalItems / partitionCount);
        
        var partitions = new List<BatchPartition>();
        for (int i = 0; i < partitionCount; i++)
        {
            var startSeq = minSeq + (long)i * itemsPerPartition;
            var endSeq = i == partitionCount - 1 ? maxSeq : startSeq + itemsPerPartition - 1;
            
            if (startSeq > maxSeq) break;
            
            partitions.Add(new BatchPartition
            {
                ExecutionId = executionId,
                PartitionIndex = i,
                PartitionKey = $"{jobName}-{executionId}-{i}",
                StartSequence = startSeq,
                EndSequence = endSeq,
                ChunkSize = chunkSize
            });
        }
        
        // Persist partition execution records
        await _dbContext.PartitionExecutions.AddRangeAsync(partitions.Select(p => 
            new BatchPartitionExecution
            {
                ExecutionId = executionId,
                PartitionIndex = p.PartitionIndex,
                PartitionKey = p.PartitionKey,
                Status = "CREATED",
                StartTime = DateTimeOffset.UtcNow
            }));
        
        await _dbContext.SaveChangesAsync();
        return partitions;
    }
}
```

**Why Sequence-Based Partitioning?**
- **O(1) range queries**: `WHERE item_seq BETWEEN @start AND @end`
- **No OFFSET/LIMIT**: Performance doesn't degrade with table size
- **Natural ordering**: Preserves insertion order
- **Easy restart**: Resume from last sequence number

## Keyset Seek — O(1) Pagination

```csharp
public sealed class KeysetStagingItemReader<T> where T : class
{
    private readonly BatchDbContext _dbContext;
    private readonly BatchPartition _partition;
    private readonly Func<string, T> _deserializer;
    private long _currentSequence;
    private bool _exhausted;
    
    public KeysetStagingItemReader(BatchDbContext dbContext, BatchPartition partition, 
        Func<string, T> deserializer, ILogger logger)
    {
        _dbContext = dbContext;
        _partition = partition;
        _deserializer = deserializer;
        _currentSequence = partition.StartSequence - 1;
    }
    
    public async Task<IReadOnlyList<T>> ReadChunkAsync(CancellationToken ct)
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
            .ToListAsync(ct);
        
        if (items.Count == 0)
        {
            var anyRemaining = await _dbContext.StagingItems
                .AnyAsync(i => i.ItemSeq > _currentSequence && i.ItemSeq <= _partition.EndSequence && i.Status == "PENDING", ct);
            if (!anyRemaining) _exhausted = true;
            return [];
        }
        
        var results = items.Select(item =>
        {
            _currentSequence = item.ItemSeq;
            return _deserializer(item.Payload);
        }).ToList();
        
        return results;
    }
    
    // Checkpoint for restartability
    public CheckpointState GetCheckpoint() => new(
        LastSequence: _currentSequence,
        Exhausted: _exhausted,
        PartitionKey: _partition.PartitionKey);
    
    public void RestoreCheckpoint(CheckpointState checkpoint)
    {
        _currentSequence = checkpoint.LastSequence;
        _exhausted = checkpoint.Exhausted;
    }
}

public sealed record CheckpointState(long LastSequence, bool Exhausted, string PartitionKey)
{
    public string ToJson() => JsonSerializer.Serialize(this);
    public static CheckpointState FromJson(string json) => JsonSerializer.Deserialize<CheckpointState>(json)!;
}
```

**SQL Comparison:**
| Approach | Query | Performance |
|----------|-------|-------------|
| **OFFSET/LIMIT** | `SELECT * FROM items ORDER BY id LIMIT 1000 OFFSET 1000000` | **O(N)** - scans 1M rows |
| **Keyset Seek** | `SELECT * FROM items WHERE id > 1000000 ORDER BY id LIMIT 1000` | **O(1)** - index seek |

## Checkpoint & Restart

```csharp
// After each chunk - persist checkpoint
var checkpoint = reader.GetCheckpoint();
await _dbContext.PartitionExecutions
    .Where(p => p.ExecutionId == partition.ExecutionId && p.PartitionIndex == partition.PartitionIndex)
    .ExecuteUpdateAsync(p => p
        .SetProperty(x => x.CheckpointData, checkpoint.ToJson())
        .SetProperty(x => x.UpdatedAt, DateTimeOffset.UtcNow));

// On restart - restore checkpoint
var checkpoint = CheckpointState.FromJson(partitionExecution.CheckpointData);
reader.RestoreCheckpoint(checkpoint);
```

## DLQ Isolation — REQUIRES_NEW Transaction

```csharp
public sealed class BatchItemWriter
{
    public async Task<WriteResult> WriteChunkAsync(BatchPartition partition, 
        IReadOnlyList<BulkTransactionItem> items, 
        IReadOnlyList<ProcessingResult> results, CancellationToken ct)
    {
        var writeCount = 0L;
        var skipCount = 0L;
        
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(ct);
        
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var result = results[i];
                
                if (result.Success)
                {
                    // Mark completed
                    await _dbContext.StagingItems
                        .Where(s => s.ItemSeq == item.SequenceNumber)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(x => x.Status, "COMPLETED")
                            .SetProperty(x => x.ProcessedAt, DateTimeOffset.UtcNow), ct);
                    writeCount++;
                }
                else
                {
                    // DLQ with REQUIRES_NEW (separate transaction)
                    await WriteToDeadLetterAsync(partition.ExecutionId, item, result.Error!, ct);
                    skipCount++;
                }
            }
            
            // Update partition progress
            await _dbContext.PartitionExecutions
                .Where(p => p.ExecutionId == partition.ExecutionId && p.PartitionIndex == partition.PartitionIndex)
                .ExecuteUpdateAsync(p => p
                    .SetProperty(x => x.ReadCount, x => x.ReadCount + items.Count)
                    .SetProperty(x => x.WriteCount, x => x.WriteCount + writeCount)
                    .SetProperty(x => x.SkipCount, x => x.SkipCount + skipCount), ct);
            
            await transaction.CommitAsync(ct);
            return new WriteResult(writeCount, skipCount);
        }
        catch { throw; }
    }
    
    // REQUIRES_NEW equivalent - separate connection/transaction
    private async Task WriteToDeadLetterAsync(string executionId, BulkTransactionItem item, string error, CancellationToken ct)
    {
        await using var dlqConnection = _dbContext.Database.GetDbConnection();
        if (dlqConnection.State != ConnectionState.Open)
            await dlqConnection.OpenAsync(ct);
        
        await using var dlqTransaction = await dlqConnection.BeginTransactionAsync(ct);
        
        try
        {
            var cmd = dlqConnection.CreateCommand();
            cmd.Transaction = dlqTransaction;
            cmd.CommandText = @"
                INSERT INTO batch_dead_letters (execution_id, item_seq, tenant_id, item_id, payload, error_message, failed_at, retry_count)
                VALUES (@executionId, @itemSeq, @tenantId, @itemId, @payload, @errorMessage, @failedAt, @retryCount)";
            
            // Add parameters...
            await cmd.ExecuteNonQueryAsync(ct);
            await dlqTransaction.CommitAsync(ct);
        }
        catch { await dlqTransaction.RollbackAsync(ct); throw; }
    }
}
```

## Hangfire Scheduling

```csharp
services.AddHangfire(config => 
    config.UsePostgreSqlStorage(connectionString));

services.AddHangfireServer(options =>
    options.WorkerCount = Environment.ProcessorCount);

// Recurring EOD Settlement at 00:15 UTC
RecurringJob.AddOrUpdate<IEodSettlementJob>(
    "eod-settlement",
    job => job.ExecuteAsync(CancellationToken.None),
    "15 0 * * *");

// Dashboard at /hangfire
app.UseHangfireDashboard("/hangfire", new DashboardOptions
{
    Authorization = [new HangfireAuthorizationFilter()]
});
```

## What's Next

[Part 5: Chaos Engineering — Flash Sales & Resilience with Polly](series-3-dotnet10-deep-dive/05-chaos-engineering.md) — Simmy fault injection, circuit breaker testing, and resilience validation.