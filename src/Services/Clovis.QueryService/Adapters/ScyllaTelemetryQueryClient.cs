namespace Clovis.QueryService.Adapters;

using Clovis.Common.Domain;
using Clovis.QueryService.Configuration;
using Clovis.Observability;
using Cassandra;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Diagnostics.Metrics;

/// <summary>
/// ScyllaDB telemetry query client for daily time-series queries.
/// Equivalent to Java's ScyllaTelemetryQueryClient.
/// </summary>
public sealed class ScyllaTelemetryQueryClient
{
    private readonly ISession _session;
    private readonly ScyllaDBQueryOptions _options;
    private readonly PreparedStatement _telemetryQuery;
    private readonly Meter _meter;
    private readonly Counter<long> _queriesExecuted;
    private readonly Counter<long> _queryErrors;
    private readonly Histogram<double> _queryLatency;

    public ScyllaTelemetryQueryClient(IOptions<ScyllaDBQueryOptions> options)
    {
        _options = options.Value;

        var cluster = Cluster.Builder()
            .AddContactPoints(_options.ContactPoints.Split(','))
            .WithCredentials(_options.Username, _options.Password)
            .WithLoadBalancingPolicy(new TokenAwarePolicy(new DCAwareRoundRobinPolicy()))
            .Build();

        _session = cluster.Connect(_options.Keyspace);

        _meter = new Meter("Clovis.QueryService.ScyllaDB");
        _queriesExecuted = _meter.CreateCounter<long>("clovis.query.scylladb.executed", description: "ScyllaDB queries executed");
        _queryErrors = _meter.CreateCounter<long>("clovis.query.scylladb.errors", description: "ScyllaDB query errors");
        _queryLatency = _meter.CreateHistogram<double>("clovis.query.scylladb.latency.ms", description: "ScyllaDB query latency");

        var cql = $@"
            SELECT event_id, transaction_id, account_id, counterparty_id, amount, currency, region, risk_score, risk_decision, occurred_at
            FROM {_options.TelemetryTable}
            WHERE tenant_id = ? AND bucket_day = ?
            ORDER BY occurred_at DESC
            LIMIT ?";

        _telemetryQuery = _session.Prepare(cql);
        _telemetryQuery.SetConsistencyLevel(_options.ReadConsistency);
    }

    /// <summary>
    /// Gets daily time-series telemetry for a tenant.
    /// </summary>
    public async Task<IReadOnlyList<TelemetryEventDto>> GetTelemetryAsync(
        string tenantId,
        DateOnly bucketDay,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var bound = _telemetryQuery.Bind(tenantId, bucketDay, limit);
            var rowSet = await _session.ExecuteAsync(bound).ConfigureAwait(false);

            var results = rowSet.Select(row => new TelemetryEventDto(
                row.GetValue<string>("event_id"),
                row.GetValue<string>("transaction_id"),
                row.GetValue<string>("account_id"),
                row.GetValue<string>("counterparty_id"),
                row.GetValue<decimal>("amount"),
                row.GetValue<string>("currency"),
                row.GetValue<string>("region"),
                row.GetValue<double>("risk_score"),
                row.GetValue<string>("risk_decision"),
                row.GetValue<DateTime>("occurred_at")
            )).ToList();

            stopwatch.Stop();
            _queriesExecuted.Add(1);
            _queryLatency.Record(stopwatch.Elapsed.TotalMilliseconds);

            return results;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _queryErrors.Add(1, new KeyValuePair<string, object?>("error", ex.GetType().Name));
            throw;
        }
    }

    public void Dispose()
    {
        _session?.Dispose();
        _session?.Cluster?.Dispose();
        _meter.Dispose();
    }
}

/// <summary>
/// Telemetry event DTO for query results.
/// </summary>
public sealed record TelemetryEventDto(
    string EventId,
    string TransactionId,
    string AccountId,
    string CounterpartyId,
    decimal Amount,
    string Currency,
    string Region,
    double RiskScore,
    string RiskDecision,
    DateTime OccurredAt);