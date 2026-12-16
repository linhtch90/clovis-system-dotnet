namespace Clovis.StreamProcessor.Sinks;

using Clovis.Common.Domain;
using Clovis.StreamProcessor.Configuration;
using Clovis.Observability;
using Cassandra;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Diagnostics.Metrics;

/// <summary>
/// ScyllaDB CQL sink using UNLOGGED BATCH for high-throughput telemetry writes.
/// Partitioned by (tenant_id, bucket_day) with clustering by occurred_at DESC.
/// </summary>
public sealed class ScyllaCqlTelemetrySinkClient : IAsyncDisposable
{
    private readonly ISession _session;
    private readonly ScyllaDBSinkOptions _options;
    private readonly Meter _meter;
    private readonly Counter<long> _rowsInserted;
    private readonly Counter<long> _insertErrors;
    private readonly Histogram<double> _insertLatency;
    private readonly PreparedStatement _insertStatement;
    private bool _disposed;

    public ScyllaCqlTelemetrySinkClient(
        IOptions<ScyllaDBSinkOptions> options)
    {
        _options = options.Value;

        var cluster = Cluster.Builder()
            .AddContactPoints(_options.ContactPoints.Split(','))
            .WithCredentials(_options.Username, _options.Password)
            .WithLoadBalancingPolicy(new TokenAwarePolicy(new DCAwareRoundRobinPolicy()))
            .WithRetryPolicy(new DefaultRetryPolicy())
            .Build();

        _session = cluster.Connect(_options.Keyspace);

        _meter = new Meter("Clovis.StreamProcessor.ScyllaDB");
        _rowsInserted = _meter.CreateCounter<long>("clovis.sink.scylladb.rows_inserted", description: "Rows inserted into ScyllaDB");
        _insertErrors = _meter.CreateCounter<long>("clovis.sink.scylladb.errors", description: "ScyllaDB insert errors");
        _insertLatency = _meter.CreateHistogram<double>("clovis.sink.scylladb.latency.ms", description: "ScyllaDB insert latency");

        // Prepare UNLOGGED BATCH insert statement
        var cql = $@"
            BEGIN UNLOGGED BATCH
                INSERT INTO {_options.Table} (tenant_id, bucket_day, occurred_at, event_id, transaction_id, account_id, counterparty_id, amount, currency, region, risk_score, risk_decision)
                VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?);
            APPLY BATCH;";

        _insertStatement = _session.Prepare(cql);
        _insertStatement.SetConsistencyLevel(_options.WriteConsistency);
    }

    /// <summary>
    /// Inserts events using UNLOGGED BATCH.
    /// </summary>
    public async Task InsertAsync(IReadOnlyList<ValidatedTransactionEvent> events, CancellationToken cancellationToken = default)
    {
        if (events.Count == 0) return;

        var batch = new BatchStatement();
        
        foreach (var e in events)
        {
            var bucketDay = e.OccurredAt.Date;
            var occurredAt = e.OccurredAt.UtcDateTime;

            batch.Add(_insertStatement.Bind(
                e.TenantId ?? "unknown",
                bucketDay,
                occurredAt,
                e.EventId,
                e.TransactionId,
                e.AccountId,
                e.CounterpartyId,
                e.Amount,
                e.Currency,
                e.Region,
                e.RiskScore,
                e.RiskDecision));
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            await _session.ExecuteAsync(batch).ConfigureAwait(false);
            
            stopwatch.Stop();
            _rowsInserted.Add(events.Count);
            _insertLatency.Record(stopwatch.Elapsed.TotalMilliseconds);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _insertErrors.Add(1, new KeyValuePair<string, object?>("error", ex.GetType().Name));
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        _session?.Dispose();
        _session?.Cluster?.Dispose();
        _meter.Dispose();
    }
}