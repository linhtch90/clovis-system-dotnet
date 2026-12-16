namespace Clovis.StreamProcessor.Sinks;

using Clovis.Common.Domain;
using Clovis.Observability;
using Clovis.Observability.Middleware;
using Clovis.StreamProcessor.Configuration;
using Microsoft.Extensions.Options;
using System.Diagnostics;

/// <summary>
/// Orchestrates parallel fan-out to ClickHouse, ScyllaDB, and Redis invalidation.
/// Equivalent to Java's PolyglotAnalyticsSink with StructuredTaskScope.
/// </summary>
public sealed class PolyglotAnalyticsSink
{
    private readonly ClickHouseHttpSinkClient _clickHouseSink;
    private readonly ScyllaCqlTelemetrySinkClient _scyllaSink;
    private readonly RedisCacheInvalidationPublisher _redisInvalidation;
    private readonly StreamProcessorOptions _options;
    private readonly ILogger<PolyglotAnalyticsSink> _logger;

    public PolyglotAnalyticsSink(
        ClickHouseHttpSinkClient clickHouseSink,
        ScyllaCqlTelemetrySinkClient scyllaSink,
        RedisCacheInvalidationPublisher redisInvalidation,
        IOptions<StreamProcessorOptions> options,
        ILogger<PolyglotAnalyticsSink> logger)
    {
        _clickHouseSink = clickHouseSink;
        _scyllaSink = scyllaSink;
        _redisInvalidation = redisInvalidation;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Fans out events to all sinks in parallel.
    /// </summary>
    public async Task ProcessBatchAsync(
        IReadOnlyList<ValidatedTransactionEvent> events,
        CancellationToken cancellationToken = default)
    {
        using var activity = ActivitySourceProvider.Source.StartActivity("sink.fanout", ActivityKind.Internal);
        activity?.SetTag("batch_size", events.Count);

        var tasks = new List<Task>
        {
            _clickHouseSink.AddAsync(events, cancellationToken),
            _scyllaSink.InsertAsync(events, cancellationToken),
            InvalidateCacheAsync(events, cancellationToken)
        };

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in polyglot sink fan-out: BatchSize={Count}", events.Count);
            throw;
        }
    }

    private async Task InvalidateCacheAsync(
        IReadOnlyList<ValidatedTransactionEvent> events,
        CancellationToken cancellationToken)
    {
        // Extract unique account IDs for cache invalidation
        var accountIds = events.Select(e => e.AccountId).Distinct().ToList();
        var invalidationKeys = accountIds.Select(id => $"account:{id}").ToList();

        if (invalidationKeys.Count > 0)
        {
            await _redisInvalidation.InvalidateAsync(invalidationKeys, cancellationToken);
        }
    }
}