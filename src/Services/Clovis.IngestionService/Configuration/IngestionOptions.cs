namespace Clovis.IngestionService.Configuration;

/// <summary>
/// Configuration for the ingestion service.
/// </summary>
public sealed class IngestionOptions
{
    public const string SectionName = "Clovis:IngestionService";

    public DownstreamServiceOptions RiskEngine { get; init; } = new();
    public DownstreamServiceOptions LedgerService { get; init; } = new();
}

/// <summary>
/// Downstream service configuration.
/// </summary>
public sealed class DownstreamServiceOptions
{
    public string BaseUrl { get; init; } = string.Empty;
    public int TimeoutSeconds { get; init; } = 10;
    public ResilienceOptions Resilience { get; init; } = new();
}

/// <summary>
/// Resilience options for downstream calls.
/// </summary>
public sealed class ResilienceOptions
{
    public bool CircuitBreakerEnabled { get; init; } = true;
    public bool BulkheadEnabled { get; init; } = true;
    public int MaxParallelism { get; init; } = 50;
    public int MaxQueuingActions { get; init; } = 200;
    public bool TimeoutEnabled { get; init; } = true;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);
    public bool RetryEnabled { get; init; } = false;
}