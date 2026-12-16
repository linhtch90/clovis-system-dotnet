namespace Clovis.QueryService.Adapters;

using Clovis.Common.Domain;
using Clovis.QueryService.Configuration;
using Clovis.Observability;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;

/// <summary>
/// ClickHouse OLAP query client for parameterized analytical queries.
/// Equivalent to Java's ClickHouseOlapQueryClient.
/// </summary>
public sealed class ClickHouseOlapQueryClient
{
    private readonly HttpClient _httpClient;
    private readonly ClickHouseQueryOptions _options;
    private readonly Meter _meter;
    private readonly Counter<long> _queriesExecuted;
    private readonly Counter<long> _queryErrors;
    private readonly Histogram<double> _queryLatency;

    public ClickHouseOlapQueryClient(
        HttpClient httpClient,
        IOptions<ClickHouseQueryOptions> options)
    {
        _httpClient = httpClient;
        _options = options.Value;

        _meter = new Meter("Clovis.QueryService.ClickHouse");
        _queriesExecuted = _meter.CreateCounter<long>("clovis.query.clickhouse.executed", description: "ClickHouse queries executed");
        _queryErrors = _meter.CreateCounter<long>("clovis.query.clickhouse.errors", description: "ClickHouse query errors");
        _queryLatency = _meter.CreateHistogram<double>("clovis.query.clickhouse.latency.ms", description: "ClickHouse query latency");
    }

    /// <summary>
    /// Gets real-time tenant summary with quantiles.
    /// </summary>
    public async Task<AnalyticsSummaryDto?> GetTenantSummaryAsync(
        string tenantId,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        CancellationToken cancellationToken = default)
    {
        var query = $@"
            SELECT
                '{tenantId}' as tenant_id,
                count() as total_transactions,
                sum(amount) as total_volume,
                avg(risk_score) as average_risk_score,
                quantile(0.99)(risk_score) as p99_risk_score,
                countIf(risk_score > 0.7) as high_risk_count,
                '{windowStart:yyyy-MM-dd HH:mm:ss}' as window_start,
                '{windowEnd:yyyy-MM-dd HH:mm:ss}' as window_end
            FROM {_options.Database}.{_options.SummaryTable}
            WHERE tenant_id = {{tenantId:String}}
              AND occurred_at >= {{windowStart:DateTime64(3)}}
              AND occurred_at <= {{windowEnd:DateTime64(3)}}
            FORMAT JSONEachRow";

        var url = $"{_options.ConnectionString}/?query={Uri.EscapeDataString(query)}";

        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Content = new StringContent(
                JsonSerializer.Serialize(new { tenantId, windowStart, windowEnd }),
                System.Text.Encoding.UTF8, "application/json");

            var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = JsonSerializer.Deserialize<ClickHouseSummaryResult>(json);

            stopwatch.Stop();
            _queriesExecuted.Add(1);
            _queryLatency.Record(stopwatch.Elapsed.TotalMilliseconds);

            return result != null ? new AnalyticsSummaryDto(
                result.TenantId,
                result.TotalTransactions,
                result.TotalVolume,
                result.AverageRiskScore,
                result.P99RiskScore,
                result.HighRiskCount,
                windowStart,
                windowEnd) : null;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _queryErrors.Add(1, new KeyValuePair<string, object?>("error", ex.GetType().Name));
            throw;
        }
    }

    private sealed class ClickHouseSummaryResult
    {
        public string TenantId { get; set; } = string.Empty;
        public long TotalTransactions { get; set; }
        public decimal TotalVolume { get; set; }
        public double AverageRiskScore { get; set; }
        public double P99RiskScore { get; set; }
        public long HighRiskCount { get; set; }
        public string WindowStart { get; set; } = string.Empty;
        public string WindowEnd { get; set; } = string.Empty;
    }
}