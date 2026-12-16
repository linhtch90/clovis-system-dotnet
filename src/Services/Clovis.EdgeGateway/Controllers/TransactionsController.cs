namespace Clovis.EdgeGateway.Controllers;

using Clovis.Common.Domain;
using Clovis.Observability;
using Microsoft.AspNetCore.Mvc;
using System.Net.Http.Json;

/// <summary>
/// Edge Gateway API controller for transaction submission.
/// </summary>
[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public sealed class TransactionsController : ControllerBase
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<TransactionsController> _logger;

    public TransactionsController(
        IHttpClientFactory httpClientFactory,
        ILogger<TransactionsController> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>
    /// Submits a financial transaction for processing.
    /// </summary>
    /// <param name="command">The transaction command.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Transaction receipt with status.</returns>
    /// <response code="202">Transaction accepted for processing</response>
    /// <response code="200">Idempotent replay of previous transaction</response>
    /// <response code="409">Duplicate in-flight request</response>
    /// <response code="422">Risk evaluation rejected the transaction</response>
    /// <response code="429">Rate limit exceeded</response>
    [HttpPost("transactions")]
    [ProducesResponseType(typeof(TransactionReceipt), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(TransactionReceipt), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<TransactionReceipt>> SubmitTransaction(
        [FromBody] TransactionCommand command,
        CancellationToken cancellationToken = default)
    {
        var correlationId = RequestContextHolder.Current.CorrelationId;
        var tenantId = RequestContextHolder.Current.TenantId;
        var idempotencyKey = RequestContextHolder.Current.IdempotencyKey;

        _logger.LogInformation(
            "Transaction received: CorrelationId={CorrelationId} TenantId={TenantId} AccountId={AccountId} Amount={Amount} Currency={Currency}",
            correlationId, tenantId, command.AccountId, command.Amount, command.Currency);

        var client = _httpClientFactory.CreateClient("ingestion-service");

        var request = new
        {
            command.AccountId,
            command.CounterpartyId,
            command.Amount,
            command.Currency,
            command.Region,
            command.DeviceFingerprint,
            command.Metadata
        };

        var response = await client.PostAsJsonAsync("/api/v1/transactions", request, cancellationToken);

        if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(cancellationToken: cancellationToken);
            return Conflict(problem);
        }

        if (response.StatusCode == System.Net.HttpStatusCode.UnprocessableEntity)
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(cancellationToken: cancellationToken);
            return StatusCode(StatusCodes.Status422UnprocessableEntity, problem);
        }

        response.EnsureSuccessStatusCode();

        var receipt = await response.Content.ReadFromJsonAsync<TransactionReceipt>(cancellationToken: cancellationToken);

        if (receipt!.IdempotentReplay)
        {
            return Ok(receipt);
        }

        return Accepted(receipt);
    }
}