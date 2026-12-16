namespace Clovis.LedgerService.Controllers;

using Clovis.Common.Domain;
using Clovis.LedgerService.Domain;
using Microsoft.AspNetCore.Mvc;

/// <summary>
/// Ledger Service API controller for ACID transaction processing.
/// </summary>
[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public sealed class LedgerController : ControllerBase
{
    private readonly LedgerCommandService _ledgerService;
    private readonly ILogger<LedgerController> _logger;

    public LedgerController(
        LedgerCommandService ledgerService,
        ILogger<LedgerController> logger)
    {
        _ledgerService = ledgerService;
        _logger = logger;
    }

    /// <summary>
    /// Creates a ledger entry for a committed transaction.
    /// </summary>
    /// <param name="request">Ledger entry request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Commit result.</returns>
    /// <response code="201">Ledger entry created successfully</response>
    /// <response code="409">Concurrency conflict or insufficient funds</response>
    [HttpPost("ledger/entries")]
    [ProducesResponseType(typeof(LedgerCommitResult), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<LedgerCommitResult>> CreateLedgerEntry(
        [FromBody] CreateLedgerEntryRequest request,
        CancellationToken cancellationToken = default)
    {
        var correlationId = RequestContextHolder.Current.CorrelationId;
        var tenantId = RequestContextHolder.Current.TenantId;
        var idempotencyKey = RequestContextHolder.Current.IdempotencyKey;

        _logger.LogInformation(
            "Ledger commit request: CorrelationId={CorrelationId} TransactionId={TransactionId} AccountId={AccountId} Amount={Amount}",
            correlationId, request.TransactionId, request.AccountId, request.Amount);

        try
        {
            var result = await _ledgerService.ProcessTransactionAsync(
                request.TransactionId,
                request.AccountId,
                request.CounterpartyId,
                request.Amount,
                request.Currency,
                request.Region,
                tenantId,
                correlationId,
                idempotencyKey,
                cancellationToken);

            return Created($"/api/v1/ledger/entries/{request.TransactionId}", result);
        }
        catch (InsufficientFundsException ex)
        {
            var problem = new ProblemDetails
            {
                Type = "https://clovis.io/errors/insufficient-funds",
                Title = "Insufficient Funds",
                Status = StatusCodes.Status409Conflict,
                Detail = ex.Message,
                Instance = HttpContext.Request.Path,
                Extensions =
                {
                    ["correlationId"] = correlationId,
                    ["tenantId"] = tenantId,
                    ["accountId"] = ex.AccountId,
                    ["availableBalance"] = ex.AvailableBalance,
                    ["requestedAmount"] = ex.RequestedAmount
                }
            };
            return Conflict(problem);
        }
        catch (ConcurrencyException ex)
        {
            var problem = new ProblemDetails
            {
                Type = "https://clovis.io/errors/concurrency-conflict",
                Title = "Concurrency Conflict",
                Status = StatusCodes.Status409Conflict,
                Detail = ex.Message,
                Instance = HttpContext.Request.Path,
                Extensions =
                {
                    ["correlationId"] = correlationId,
                    ["tenantId"] = tenantId
                }
            };
            return Conflict(problem);
        }
    }
}

/// <summary>
/// Request to create a ledger entry.
/// </summary>
public sealed record CreateLedgerEntryRequest(
    string TransactionId,
    string AccountId,
    string CounterpartyId,
    decimal Amount,
    string Currency,
    string Region);