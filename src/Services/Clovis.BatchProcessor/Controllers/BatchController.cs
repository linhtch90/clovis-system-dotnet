namespace Clovis.BatchProcessor.Controllers;

using Clovis.BatchProcessor.Jobs;
using Clovis.Common.Domain;
using Microsoft.AspNetCore.Mvc;

/// <summary>
/// Batch Processor API controller for job management.
/// </summary>
[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public sealed class BatchController : ControllerBase
{
    private readonly BatchJobOrchestrationService _orchestration;
    private readonly BatchDbContext _dbContext;
    private readonly ILogger<BatchController> _logger;

    public BatchController(
        BatchJobOrchestrationService orchestration,
        BatchDbContext dbContext,
        ILogger<BatchController> logger)
    {
        _orchestration = orchestration;
        _dbContext = dbContext;
        _logger = logger;
    }

    /// <summary>
    /// Launches a batch job.
    /// </summary>
    /// <param name="request">Job launch request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Job execution details.</returns>
    /// <response code="200">Job launched successfully</response>
    /// <response code="400">Invalid job name</response>
    [HttpPost("batch/jobs/launch")]
    [ProducesResponseType(typeof(BatchJobExecutionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<BatchJobExecutionDto>> LaunchJob(
        [FromBody] BatchJobLaunchRequest request,
        CancellationToken cancellationToken = default)
    {
        var correlationId = RequestContextHolder.Current.CorrelationId;
        var tenantId = RequestContextHolder.Current.TenantId;

        _logger.LogInformation("Launching batch job: CorrelationId={CorrelationId} JobName={JobName}", correlationId, request.JobName);

        return request.JobName switch
        {
            "bulkTransactionIngestionJob" => Ok(await _orchestration.LaunchBulkIngestionJobAsync(request, cancellationToken)),
            "dailySettlementReconciliationJob" => Ok(await _orchestration.LaunchEodSettlementJobAsync(request, cancellationToken)),
            "outboxHousekeepingJob" => Ok(await _orchestration.LaunchOutboxHousekeepingJobAsync(request, cancellationToken)),
            _ => BadRequest(new ProblemDetails
            {
                Type = "https://clovis.io/errors/invalid-job",
                Title = "Invalid Job Name",
                Status = StatusCodes.Status400BadRequest,
                Detail = $"Unknown job: {request.JobName}. Valid jobs: bulkTransactionIngestionJob, dailySettlementReconciliationJob, outboxHousekeepingJob",
                Instance = HttpContext.Request.Path
            })
        };
    }

    /// <summary>
    /// Gets batch job execution status.
    /// </summary>
    /// <param name="executionId">Execution identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Job execution details.</returns>
    /// <response code="200">Execution found</response>
    /// <response code="404">Execution not found</response>
    [HttpGet("batch/executions/{executionId}")]
    [ProducesResponseType(typeof(BatchJobExecutionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BatchJobExecutionDto>> GetExecution(
        string executionId,
        CancellationToken cancellationToken = default)
    {
        var execution = await _dbContext.JobExecutions
            .FirstOrDefaultAsync(e => e.ExecutionId == executionId, cancellationToken);

        if (execution == null)
        {
            return NotFound(new ProblemDetails
            {
                Type = "https://clovis.io/errors/execution-not-found",
                Title = "Execution Not Found",
                Status = StatusCodes.Status404NotFound,
                Detail = $"Batch execution not found: {executionId}",
                Instance = HttpContext.Request.Path
            });
        }

        return Ok(new BatchJobExecutionDto(
            execution.ExecutionId,
            execution.JobName,
            Enum.Parse<BatchExecutionStatus>(execution.Status, true),
            execution.StartTime,
            execution.EndTime,
            execution.ReadCount,
            execution.WriteCount,
            execution.SkipCount,
            execution.ErrorMessage));
    }

    /// <summary>
    /// Gets EOD settlement statements for a date.
    /// </summary>
    /// <param name="settlementDate">Settlement date (YYYY-MM-DD).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of tenant settlements.</returns>
    /// <response code="200">Settlements retrieved</response>
    [HttpGet("batch/settlements/{settlementDate}")]
    [ProducesResponseType(typeof(IReadOnlyList<TenantSettlementSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<TenantSettlementSummaryDto>>> GetSettlements(
        DateOnly settlementDate,
        CancellationToken cancellationToken = default)
    {
        var settlements = await _dbContext.TenantSettlements
            .Where(s => s.SettlementDate == settlementDate)
            .OrderBy(s => s.TenantId)
            .Select(s => new TenantSettlementSummaryDto(
                s.TenantId,
                s.SettlementDate,
                s.TotalTransactions,
                s.TotalVolume,
                s.TotalFees,
                s.NetSettlementAmount,
                s.ReconciledAt ?? s.CreatedAt,
                Enum.Parse<SettlementStatus>(s.Status, true)))
            .ToListAsync(cancellationToken);

        return Ok(settlements);
    }
}