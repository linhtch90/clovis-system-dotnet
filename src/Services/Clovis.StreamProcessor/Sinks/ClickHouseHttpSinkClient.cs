namespace Clovis.StreamProcessor.Sinks;

using Clovis.Common.Domain;
using Clovis.StreamProcessor.Configuration;
using Clovis.Observability;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;

/// <summary>
/// ClickHouse HTTP sink using JSONEachRow format for bulk inserts.
/// Equivalent to Java's ClickHouseHttpSinkClient.
/// </summary>
public sealed class ClickHouseHttpSinkClient : IAsyncDisposable
{
    private readonly HttpClient _httpClient;
    private readonly ClickHouseSinkOptions _options;
    private readonly Meter _meter;
    private readonly Counter<long> _rowsInserted;
    private readonly Counter<long> _insertErrors;
    private readonly Histogram<double> _insertLatency;
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly List<ValidatedTransactionEvent> _buffer = new();
    private readonly Timer _flushTimer;
    private bool _disposed;

    public ClickHouseHttpSinkClient(
        HttpClient httpClient,
        IOptions<ClickHouseSinkOptions> options)
    {
        _httpClient = httpClient;
        _options = options.Value;

        _meter = new Meter("Clovis.StreamProcessor.ClickHouse");
        _rowsInserted = _meter.CreateCounter<long>("clovis.sink.clickhouse.rows_inserted", description: "Rows inserted into ClickHouse");
        _insertErrors = _meter.CreateCounter<long>("clovis.sink.clickhouse.errors", description: "ClickHouse insert errors");
        _insertLatency = _meter.CreateHistogram<double>("clovis.sink.clickhouse.latency.ms", description: "ClickHouse insert latency");

        _flushTimer = new Timer(async _ => await FlushAsync(), null, _options.FlushInterval, _options.FlushInterval);
    }

    /// <summary>
    /// Adds events to the buffer for batch insert.
    /// </summary>
    public async Task AddAsync(IReadOnlyList<ValidatedTransactionEvent> events, CancellationToken cancellationToken = default)
    {
        await _flushLock.WaitAsync(cancellationToken);
        try
        {
            _buffer.AddRange(events);

            if (_buffer.Count >= _options.BatchSize)
            {
                await FlushInternalAsync(cancellationToken);
            }
        }
        finally
        {
            _flushLock.Release();
        }
    }

    /// <summary>
    /// Flushes the buffer to ClickHouse.
    /// </summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        await _flushLock.WaitAsync(cancellationToken);
        try
        {
            await FlushInternalAsync(cancellationToken);
        }
        finally
        {
            _flushLock.Release();
        }
    }

    private async Task FlushInternalAsync(CancellationToken cancellationToken)
    {
        if (_buffer.Count == 0) return;

        var batch = _buffer.ToList();
        _buffer.Clear();

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var json = BuildJsonEachRow(batch);
            var url = $"{_options.ConnectionString}/?query=INSERT+INTO+{_options.Database}.{_options.Table}+FORMAT+JSONEachRow";

            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
            request.Headers.Add("X-ClickHouse-Sync", "1");

            var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            stopwatch.Stop();
            _rowsInserted.Add(batch.Count);
            _insertLatency.Record(stopwatch.Elapsed.TotalMilliseconds);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _insertErrors.Add(1, new KeyValuePair<string, object?>("error", ex.GetType().Name));
            
            // Re-add to buffer for retry (with limit to prevent memory growth)
            if (_buffer.Count < _options.BatchSize * 10)
            {
                _buffer.InsertRange(0, batch);
            }
            throw;
        }
    }

    private string BuildJsonEachRow(IReadOnlyList<ValidatedTransactionEvent> events)
    {
        var sb = new StringBuilder();
        foreach (var e in events)
        {
            sb.AppendLine(JsonSerializer.Serialize(new
            {
                event_id = e.EventId,
                transaction_id = e.TransactionId,
                account_id = e.AccountId,
                counterparty_id = e.CounterpartyId,
                amount = e.Amount,
                currency = e.Currency,
                region = e.Region,
                risk_score = e.RiskScore,
                risk_decision = e.RiskDecision,
                occurred_at = e.OccurredAt.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                tenant_id = e.TenantId // Add if available in event
            }));
        }
        return sb.ToString();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        _flushTimer.Dispose();
        await FlushAsync();
        _meter.Dispose();
        _flushLock.Dispose();
    }
}