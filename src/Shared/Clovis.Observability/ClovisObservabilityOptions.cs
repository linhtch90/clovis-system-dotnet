namespace Clovis.Observability;

/// <summary>
/// Configuration options for Clovis observability.
/// </summary>
public sealed class ClovisObservabilityOptions
{
    public const string SectionName = "Clovis:Observability";

    /// <summary>
    /// Service name for telemetry.
    /// </summary>
    public string ServiceName { get; init; } = "clovis";

    /// <summary>
    /// OTLP endpoint for traces/metrics/logs.
    /// </summary>
    public string OtlpEndpoint { get; init; } = "http://localhost:4317";

    /// <summary>
    /// Whether to enable console exporter for development.
    /// </summary>
    public bool EnableConsoleExporter { get; init; } = false;

    /// <summary>
    /// Sampling ratio for traces (0.0 - 1.0).
    /// </summary>
    public double TraceSamplingRatio { get; init; } = 1.0;

    /// <summary>
    /// Enable Prometheus metrics endpoint.
    /// </summary>
    public bool EnablePrometheusMetrics { get; init; } = true;

    /// <summary>
    /// Prometheus metrics endpoint path.
    /// </summary>
    public string MetricsEndpointPath { get; init; } = "/metrics";

    /// <summary>
    /// Correlation header names.
    /// </summary>
    public CorrelationHeaders Headers { get; init; } = new();
}

/// <summary>
/// Correlation header name configuration.
/// </summary>
public sealed class CorrelationHeaders
{
    public string CorrelationId { get; init; } = "X-Correlation-Id";
    public string TenantId { get; init; } = "X-Tenant-Id";
    public string IdempotencyKey { get; init; } = "Idempotency-Key";
    public string UserId { get; init; } = "X-User-Id";
}