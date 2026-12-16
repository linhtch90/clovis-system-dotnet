using Cassandra;

namespace Clovis.QueryService.Configuration;

/// <summary>
/// Configuration for the query service.
/// </summary>
public sealed class QueryServiceOptions
{
    public const string SectionName = "Clovis:QueryService";

    public ClickHouseQueryOptions ClickHouse { get; init; } = new();
    public ScyllaDBQueryOptions ScyllaDB { get; init; } = new();
    public CacheOptions Cache { get; init; } = new();
}

/// <summary>
/// ClickHouse OLAP query configuration.
/// </summary>
public sealed class ClickHouseQueryOptions
{
    public string ConnectionString { get; init; } = "http://localhost:8123";
    public string Database { get; init; } = "clovis";
    public string SummaryTable { get; init; } = "tenant_summary";
    public int QueryTimeoutSeconds { get; init; } = 30;
}

/// <summary>
/// ScyllaDB telemetry query configuration.
/// </summary>
public sealed class ScyllaDBQueryOptions
{
    public string ContactPoints { get; init; } = "localhost:9042";
    public string Username { get; init; } = "cassandra";
    public string Password { get; init; } = "cassandra";
    public string Keyspace { get; init; } = "clovis";
    public string TelemetryTable { get; init; } = "telemetry_by_tenant_day";
    public int DefaultLimit { get; init; } = 100;
    public ConsistencyLevel ReadConsistency { get; init; } = ConsistencyLevel.LocalOne;
}

/// <summary>
/// Cache options for query results.
/// </summary>
public sealed class CacheOptions
{
    public TimeSpan SummaryTtl { get; init; } = TimeSpan.FromMinutes(1);
    public TimeSpan TelemetryTtl { get; init; } = TimeSpan.FromMinutes(5);
}