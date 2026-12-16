namespace Clovis.RiskEngine.Controllers;

using Clovis.Common.Domain;
using Clovis.RiskEngine.Service;
using Microsoft.AspNetCore.Mvc;

/// <summary>
/// Risk Engine API controller for parallel risk evaluation.
/// </summary>
[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public sealed class RiskController : ControllerBase
{
    private readonly ParallelRiskEvaluationService _riskService;
    private readonly ILogger<RiskController> _logger;

    public RiskController(
        ParallelRiskEvaluationService riskService,
        ILogger<RiskController> logger)
    {
        _riskService = riskService;
        _logger = logger;
    }

    /// <summary>
    /// Evaluates risk for a transaction using parallel checks.
    /// </summary>
    /// <param name="request">Risk evaluation request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Risk decision (Approved, ManualReviewRequired, Rejected).</returns>
    /// <response code="200">Risk evaluation completed</response>
    [HttpPost("risk/evaluate")]
    [ProducesResponseType(typeof(RiskDecision), StatusCodes.Status200OK)]
    public async Task<ActionResult<RiskDecision>> EvaluateRisk(
        [FromBody] RiskEvaluationRequest request,
        CancellationToken cancellationToken = default)
    {
        var correlationId = RequestContextHolder.Current.CorrelationId;
        var tenantId = RequestContextHolder.Current.TenantId;

        _logger.LogDebug("Risk evaluation request: CorrelationId={CorrelationId} AccountId={AccountId}", correlationId, request.AccountId);

        var decision = await _riskService.EvaluateAsync(request, cancellationToken);

        return Ok(decision);
    }
}