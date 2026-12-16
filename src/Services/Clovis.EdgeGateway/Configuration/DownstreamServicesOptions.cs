namespace Clovis.EdgeGateway.Configuration;

/// <summary>
/// Downstream service routing configuration.
/// </summary>
public sealed class DownstreamServicesOptions
{
    public const string SectionName = "Clovis:EdgeGateway:Downstream";

    public Dictionary<string, ServiceEndpoint> Services { get; init; } = new();
}

/// <summary>
/// Individual service endpoint configuration.
/// </summary>
public sealed class ServiceEndpoint
{
    public string BaseUrl { get; init; } = string.Empty;
    public int TimeoutSeconds { get; init; } = 30;
    public ResiliencePolicy Resilience { get; init; } = new();
}

/// <summary>
/// Resilience policy for a downstream service.
/// </summary>
public sealed class ResiliencePolicy
{
    public bool CircuitBreakerEnabled { get; init; } = true;
    public double FailureRatio { get; init; } = 0.5;
    public int MinimumThroughput { get; init; } = 10;
    public TimeSpan BreakDuration { get; init; } = TimeSpan.FromSeconds(30);
    public bool TimeoutEnabled { get; init; } = true;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);
    public bool RetryEnabled { get; init; } = true;
    public int MaxRetries { get; init; } = 2;
}