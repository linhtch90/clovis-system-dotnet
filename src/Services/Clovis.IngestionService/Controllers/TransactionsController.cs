namespace Clovis.IngestionService.Controllers;

using Clovis.Common.Domain;
using Clovis.IngestionService.Orchestration;
using Clovis.Observability;
using Microsoft.AspNetCore.Mvc;
using System.Net.Http.Json;

/// <summary>
/// Ingestion Service API controller for transaction processing.
/// </summary>
[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public sealed class TransactionsController : ControllerBase
{
    private readonly IngestionOrchestrationUseCase _orchestration;
    private readonly ILogger<TransactionsController> _logger;

    public TransactionsController(
        IngestionOrchestrationUseCase orchestration,
        ILogger<TransactionsController> logger)
    {
        _orchestration = orchestration;
        _logger = logger;
    }

    /// <summary>
    /// Processes a financial transaction through the fast path.
    /// </summary>
    /// <param name="command">The transaction command.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Transaction receipt with status.</returns>
    /// <response code="202">Transaction accepted and committed</response>
    /// <response code="200">Idempotent replay of previous transaction</response>
    /// <response code="409">Duplicate in-flight request</response>
    /// <response code="422">Risk evaluation rejected the transaction</response>
    [HttpPost("transactions")]
    [ProducesResponseType(typeof(TransactionReceipt), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(TransactionReceipt), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TransactionReceipt>> ProcessTransaction(
        [FromBody] TransactionCommand command,
        CancellationToken cancellationToken = default)
    {
        var correlationId = RequestContextHolder.Current.CorrelationId;
        var tenantId = RequestContextHolder.Current.TenantId;
        var idempotencyKey = RequestContextHolder.Current.IdempotencyKey;

        _logger.LogInformation(
            "Processing transaction: CorrelationId={CorrelationId} TenantId={TenantId} AccountId={AccountId} Amount={Amount}",
            correlationId, tenantId, command.AccountId, command.Amount);

        try
        {
            var receipt = await _orchestration.ExecuteAsync(command, idempotencyKey, cancellationToken);

            if (receipt.IdempotentReplay)
            {
                return Ok(receipt);
            }

            if (receipt.Status == TransactionStatus.RiskRejected)
            {
                var problem = new ProblemDetails
                {
                    Type = "https://clovis.io/errors/risk-rejected",
                    Title = "Transaction Rejected by Risk Engine",
                    Status = StatusCodes.Status422UnprocessableEntity,
                    Detail = $"Transaction rejected: risk score {receipt.RiskScore:F4}",
                    Instance = HttpContext.Request.Path,
                    Extensions =
                    {
                        ["correlationId"] = correlationId,
                        ["tenantId"] = tenantId,
                        ["riskScore"] = receipt.RiskScore,
                        ["transactionId"] = receipt.TransactionId
                    }
                };
                return StatusCode(StatusCodes.Status422UnprocessableEntity, problem);
            }

            return Accepted(receipt);
        }
        catch (DuplicateInFlightException ex)
        {
            var problem = new ProblemDetails
            {
                Type = "https://clovis.io/errors/duplicate-in-flight",
                Title = "Duplicate In-Flight Request",
                Status = StatusCodes.Status409Conflict,
                Detail = ex.Message,
                Instance = HttpContext.Request.Path,
                Extensions =
                {
                    ["correlationId"] = correlationId,
                    ["tenantId"] = tenantId,
                    ["idempotencyKey"] = ex.IdempotencyKey
                }
            };
            return Conflict(problem);
        }
    }
}