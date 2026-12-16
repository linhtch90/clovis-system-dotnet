namespace Clovis.Observability.Resilience;

/// <summary>
/// Resilience configuration for Polly policies.
/// </summary>
public sealed class ClovisResilienceOptions
{
    public const string SectionName = "Clovis:Resilience";

    /// <summary>
    /// Circuit breaker options.
    /// </summary>
    public CircuitBreakerOptions CircuitBreaker { get; init; } = new();

    /// <summary>
    /// Bulkhead options.
    /// </summary>
    public BulkheadOptions Bulkhead { get; init; } = new();

    /// <summary>
    /// Timeout options.
    /// </summary>
    public TimeoutOptions Timeout { get; init; } = new();

    /// <summary>
    /// Retry options.
    /// </summary>
    public RetryOptions Retry { get; init; } = new();

    /// <summary>
    /// Rate limiter options.
    /// </summary>
    public RateLimiterOptions RateLimiter { get; init; } = new();
}

/// <summary>
/// Circuit breaker configuration.
/// </summary>
public sealed class CircuitBreakerOptions
{
    public bool Enabled { get; init; } = true;
    public double FailureRatio { get; init; } = 0.5;
    public int MinimumThroughput { get; init; } = 10;
    public TimeSpan SamplingDuration { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan BreakDuration { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Bulkhead configuration.
/// </summary>
public sealed class BulkheadOptions
{
    public bool Enabled { get; init; } = true;
    public int MaxParallelism { get; init; } = 100;
    public int MaxQueuingActions { get; init; } = 500;
}

/// <summary>
/// Timeout configuration.
/// </summary>
public sealed class TimeoutOptions
{
    public bool Enabled { get; init; } = true;
    public TimeSpan DefaultTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Retry configuration.
/// </summary>
public sealed class RetryOptions
{
    public bool Enabled { get; init; } = true;
    public int MaxRetries { get; init; } = 3;
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromMilliseconds(100);
    public double BackoffMultiplier { get; init; } = 2.0;
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Rate limiter configuration.
/// </summary>
public sealed class RateLimiterOptions
{
    public bool Enabled { get; init; } = true;
    public int PermitLimit { get; init; } = 1000;
    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(1);
}