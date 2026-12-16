namespace Clovis.BatchProcessor.Configuration;

/// <summary>
/// Configuration for the batch processor.
/// </summary>
public sealed class BatchProcessorOptions
{
    public const string SectionName = "Clovis:BatchProcessor";

    public string ConnectionString { get; init; } = "Host=localhost;Database=clovis;Username=postgres;Password=postgres";
    public PartitionOptions Partitions { get; init; } = new();
    public JobOptions Jobs { get; init; } = new();
    public HangfireOptions Hangfire { get; init; } = new();
    public SagaOptions Saga { get; init; } = new();
}

/// <summary>
/// Partition configuration for parallel processing.
/// </summary>
public sealed class PartitionOptions
{
    public int DefaultPartitionCount { get; init; } = 8;
    public int ChunkSize { get; init; } = 1000;
    public TimeSpan PartitionTimeout { get; init; } = TimeSpan.FromMinutes(30);
}

/// <summary>
/// Job configuration.
/// </summary>
public sealed class JobOptions
{
    public BulkIngestionJobOptions BulkIngestion { get; init; } = new();
    public EodSettlementJobOptions EodSettlement { get; init; } = new();
    public OutboxHousekeepingJobOptions OutboxHousekeeping { get; init; } = new();
}

/// <summary>
/// Bulk transaction ingestion job options.
/// </summary>
public sealed class BulkIngestionJobOptions
{
    public string StagingTable { get; init; } = "batch_staging_items";
    public int MaxDegreeOfParallelism { get; init; } = 8;
    public bool EnableCheckpointing { get; init; } = true;
}

/// <summary>
/// EOD settlement reconciliation job options.
/// </summary>
public sealed class EodSettlementJobOptions
{
    public string SettlementTable { get; init; } = "tenant_settlements";
    public TimeSpan ReconciliationWindow { get; init; } = TimeSpan.FromDays(1);
    public int MaxDegreeOfParallelism { get; init; } = 4;
    public decimal ToleranceThreshold { get; init; } = 0.01m;
}

/// <summary>
/// Outbox housekeeping job options.
/// </summary>
public sealed class OutboxHousekeepingJobOptions
{
    public TimeSpan RetentionPeriod { get; init; } = TimeSpan.FromDays(30);
    public int BatchSize { get; init; } = 10000;
    public int MaxDegreeOfParallelism { get; init; } = 2;
}

/// <summary>
/// Hangfire configuration.
/// </summary>
public sealed class HangfireOptions
{
    public string ConnectionString { get; init; } = "Host=localhost;Database=clovis;Username=postgres;Password=postgres";
    public int WorkerCount { get; init; } = 8;
    public bool EnableDashboard { get; init; } = true;
    public string DashboardPath { get; init; } = "/hangfire";
}

/// <summary>
/// Saga configuration for EOD settlement.
/// </summary>
public sealed class SagaOptions
{
    public string StateTable { get; init; } = "eod_settlement_sagas";
    public TimeSpan Timeout { get; init; } = TimeSpan.FromHours(2);
}