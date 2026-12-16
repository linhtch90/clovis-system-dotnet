namespace Clovis.QueryService.Adapters;

using Clovis.Common.Domain;
using Clovis.Caching;
using Clovis.QueryService.Configuration;
using Clovis.Observability;
using Microsoft.Extensions.Options;
using System.Diagnostics;

/// <summary>
/// Analytics query service with TwoTierNearCache for sub-second reads.
/// </summary>
public sealed class AnalyticsQueryService
{
    private readonly ClickHouseOlapQueryClient _clickHouseClient;
    private readonly ScyllaTelemetryQueryClient _scyllaClient;
    private readonly TwoTierNearCache<string, AnalyticsSummaryDto> _summaryCache;
    private readonly TwoTierNearCache<string, IReadOnlyList<TelemetryEventDto>> _telemetryCache;
    private readonly QueryServiceOptions _options;
    private readonly ILogger<AnalyticsQueryService> _logger;

    public AnalyticsQueryService(
        ClickHouseOlapQueryClient clickHouseClient,
        ScyllaTelemetryQueryClient scyllaClient,
        TwoTierNearCache<string, AnalyticsSummaryDto> summaryCache,
        TwoTierNearCache<string, IReadOnlyList<TelemetryEventDto>> telemetryCache,
        IOptions<QueryServiceOptions> options,
        ILogger<AnalyticsQueryService> logger)
    {
        _clickHouseClient = clickHouseClient;
        _scyllaClient = scyllaClient;
        _summaryCache = summaryCache;
        _telemetryCache = telemetryCache;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Gets cached tenant summary or queries ClickHouse.
    /// </summary>
    public async Task<AnalyticsSummaryDto?> GetTenantSummaryAsync(
        string tenantId,
        DateTimeOffset? windowStart = null,
        DateTimeOffset? windowEnd = null,
        CancellationToken cancellationToken = default)
    {
        var start = windowStart ?? DateTimeOffset.UtcNow.AddHours(-1);
        var end = windowEnd ?? DateTimeOffset.UtcNow;
        var cacheKey = $"summary:{tenantId}:{start:yyyyMMddHH}:{end:yyyyMMddHH}";

        return await _summaryCache.GetOrAddAsync(
            cacheKey,
            async _ => await _clickHouseClient.GetTenantSummaryAsync(tenantId, start, end, cancellationToken),
            _options.Cache.SummaryTtl,
            _options.Cache.SummaryTtl,
            cancellationToken);
    }

    /// <summary>
    /// Gets cached tenant telemetry or queries ScyllaDB.
    /// </summary>
    public async Task<IReadOnlyList<TelemetryEventDto>> GetTelemetryAsync(
        string tenantId,
        DateOnly bucketDay,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = $"telemetry:{tenantId}:{bucketDay:yyyyMMdd}:{limit}";

        return await _telemetryCache.GetOrAddAsync(
            cacheKey,
            async _ => await _scyllaClient.GetTelemetryAsync(tenantId, bucketDay, limit, cancellationToken),
            _options.Cache.TelemetryTtl,
            _options.Cache.TelemetryTtl,
            cancellationToken) ?? [];
    }
}