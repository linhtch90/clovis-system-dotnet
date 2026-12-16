namespace Clovis.QueryService.Controllers;

using Clovis.Common.Domain;
using Clovis.QueryService.Adapters;
using Microsoft.AspNetCore.Mvc;

/// <summary>
/// Query Service API controller for CQRS read models.
/// </summary>
[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public sealed class AnalyticsController : ControllerBase
{
    private readonly AnalyticsQueryService _queryService;
    private readonly ILogger<AnalyticsController> _logger;

    public AnalyticsController(
        AnalyticsQueryService queryService,
        ILogger<AnalyticsController> logger)
    {
        _queryService = queryService;
        _logger = logger;
    }

    /// <summary>
    /// Gets real-time tenant analytics summary from ClickHouse.
    /// </summary>
    /// <param name="tenantId">Tenant identifier.</param>
    /// <param name="windowStart">Window start (default: 1 hour ago).</param>
    /// <param name="windowEnd">Window end (default: now).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Analytics summary with quantiles.</returns>
    /// <response code="200">Analytics summary retrieved</response>
    /// <response code="404">Tenant not found</response>
    [HttpGet("analytics/tenants/{tenantId}/summary")]
    [ProducesResponseType(typeof(AnalyticsSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AnalyticsSummaryDto>> GetTenantSummary(
        string tenantId,
        [FromQuery] DateTimeOffset? windowStart = null,
        [FromQuery] DateTimeOffset? windowEnd = null,
        CancellationToken cancellationToken = default)
    {
        var correlationId = RequestContextHolder.Current.CorrelationId;

        _logger.LogDebug("Analytics summary request: CorrelationId={CorrelationId} TenantId={TenantId}", correlationId, tenantId);

        var summary = await _queryService.GetTenantSummaryAsync(tenantId, windowStart, windowEnd, cancellationToken);

        if (summary == null)
        {
            return NotFound(new ProblemDetails
            {
                Type = "https://clovis.io/errors/tenant-not-found",
                Title = "Tenant Not Found",
                Status = StatusCodes.Status404NotFound,
                Detail = $"No analytics data found for tenant: {tenantId}",
                Instance = HttpContext.Request.Path
            });
        }

        return Ok(summary);
    }

    /// <summary>
    /// Gets daily time-series telemetry for a tenant from ScyllaDB.
    /// </summary>
    /// <param name="tenantId">Tenant identifier.</param>
    /// <param name="bucketDay">Bucket day (YYYY-MM-DD).</param>
    /// <param name="limit">Maximum number of events (default: 100).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Telemetry events ordered by occurred_at DESC.</returns>
    /// <response code="200">Telemetry events retrieved</response>
    [HttpGet("analytics/tenants/{tenantId}/telemetry")]
    [ProducesResponseType(typeof(IReadOnlyList<TelemetryEventDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<TelemetryEventDto>>> GetTelemetry(
        string tenantId,
        [FromQuery] DateOnly bucketDay,
        [FromQuery] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var correlationId = RequestContextHolder.Current.CorrelationId;

        _logger.LogDebug("Telemetry request: CorrelationId={CorrelationId} TenantId={TenantId} BucketDay={BucketDay}", correlationId, tenantId, bucketDay);

        var telemetry = await _queryService.GetTelemetryAsync(tenantId, bucketDay, limit, cancellationToken);

        return Ok(telemetry);
    }
}