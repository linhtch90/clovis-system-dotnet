namespace Clovis.RiskEngine.Configuration;

/// <summary>
/// Configuration for the risk engine.
/// </summary>
public sealed class RiskEngineOptions
{
    public const string SectionName = "Clovis:RiskEngine";

    public VelocityCheckOptions VelocityCheck { get; init; } = new();
    public RuleEngineOptions RuleEngine { get; init; } = new();
    public AnomalyScorerOptions AnomalyScorer { get; init; } = new();
    public ParallelOptions Parallel { get; init; } = new();
}

/// <summary>
/// Velocity check configuration (Redis-backed).
/// </summary>
public sealed class VelocityCheckOptions
{
    public bool Enabled { get; init; } = true;
    public string RedisConnectionString { get; init; } = "localhost:6379";
    public int Database { get; init; } = 3;
    public string KeyPrefix { get; init; } = "clovis:velocity:";
    public int DefaultWindowSeconds { get; init; } = 60;
    public decimal DefaultLimit { get; init; } = 10000;
}

/// <summary>
/// Rule engine configuration (Caffeine L1 cache).
/// </summary>
public sealed class RuleEngineOptions
{
    public bool Enabled { get; init; } = true;
    public int CacheSizeLimit { get; init; } = 10000;
    public TimeSpan CacheTtl { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// Anomaly scorer configuration.
/// </summary>
public sealed class AnomalyScorerOptions
{
    public bool Enabled { get; init; } = true;
    public decimal HighAmountThreshold { get; init; } = 10000;
    public double RegionRiskMultiplier { get; init; } = 1.5;
    public double UnknownDevicePenalty { get; init; } = 0.3;
}

/// <summary>
/// Parallel execution configuration.
/// </summary>
public sealed class ParallelOptions
{
    public TimeSpan Deadline { get; init; } = TimeSpan.FromMilliseconds(25);
    public bool EnableDeadlineCancellation { get; init; } = true;
}