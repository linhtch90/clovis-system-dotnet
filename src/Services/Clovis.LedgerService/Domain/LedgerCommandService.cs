namespace Clovis.LedgerService.Domain;

using Clovis.Common.Domain;
using Clovis.LedgerService.Persistence;
using Clovis.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

/// <summary>
/// Command service for ledger operations with ACID guarantees.
/// </summary>
public sealed class LedgerCommandService
{
    private readonly LedgerDbContext _dbContext;
    private readonly ITransactionalOutboxPublisher _outboxPublisher;
    private readonly ILogger<LedgerCommandService> _logger;

    public LedgerCommandService(
        LedgerDbContext dbContext,
        ITransactionalOutboxPublisher outboxPublisher,
        ILogger<LedgerCommandService> logger)
    {
        _dbContext = dbContext;
        _outboxPublisher = outboxPublisher;
        _logger = logger;
    }

    /// <summary>
    /// Processes a transaction: debit source, credit destination, create ledger entries, stage outbox event.
    /// All in a single ACID transaction with optimistic locking.
    /// </summary>
    public async Task<LedgerCommitResult> ProcessTransactionAsync(
        string transactionId,
        string accountId,
        string counterpartyId,
        decimal amount,
        string currency,
        string region,
        string tenantId,
        string? correlationId = null,
        IdempotencyKey? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        var strategy = _dbContext.Database.CreateExecutionStrategy();
        
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
            
            try
            {
                var sourceAccount = await GetOrCreateAccountAsync(accountId, tenantId, currency, cancellationToken);
                var destAccount = await GetOrCreateAccountAsync(counterpartyId, tenantId, currency, cancellationToken);

                if (sourceAccount.AvailableBalance < amount)
                {
                    throw new InsufficientFundsException(accountId, sourceAccount.AvailableBalance, amount);
                }

                var sourceBalanceAfter = sourceAccount.AvailableBalance - amount;
                var destBalanceAfter = destAccount.AvailableBalance + amount;

                sourceAccount.AvailableBalance = sourceBalanceAfter;
                sourceAccount.UpdatedAt = DateTimeOffset.UtcNow;

                destAccount.AvailableBalance = destBalanceAfter;
                destAccount.UpdatedAt = DateTimeOffset.UtcNow;

                var debitEntry = new LedgerEntry
                {
                    EntryId = Guid.NewGuid().ToString("N"),
                    TransactionId = transactionId,
                    AccountId = accountId,
                    CounterpartyId = counterpartyId,
                    Amount = -amount,
                    Currency = currency,
                    EntryType = LedgerEntryType.Debit,
                    BalanceAfter = sourceBalanceAfter,
                    CreatedAt = DateTimeOffset.UtcNow
                };

                var creditEntry = new LedgerEntry
                {
                    EntryId = Guid.NewGuid().ToString("N"),
                    TransactionId = transactionId,
                    AccountId = counterpartyId,
                    CounterpartyId = accountId,
                    Amount = amount,
                    Currency = currency,
                    EntryType = LedgerEntryType.Credit,
                    BalanceAfter = destBalanceAfter,
                    CreatedAt = DateTimeOffset.UtcNow
                };

                _dbContext.LedgerEntries.Add(debitEntry);
                _dbContext.LedgerEntries.Add(creditEntry);

                await _dbContext.SaveChangesAsync(cancellationToken);

                await _outboxPublisher.PublishAsync(
                    new ValidatedTransactionEvent(
                        TenantId: tenantId,
                        EventId: Guid.NewGuid().ToString("N"),
                        TransactionId: transactionId,
                        AccountId: accountId,
                        CounterpartyId: counterpartyId,
                        Amount: amount,
                        Currency: currency,
                        Region: region,
                        RiskScore: 0,
                        RiskDecision: "Approved",
                        OccurredAt: DateTimeOffset.UtcNow),
                    "ValidatedTransactionEvent",
                    tenantId,
                    correlationId ?? transactionId,
                    idempotencyKey,
                    accountId,
                    cancellationToken);

                await transaction.CommitAsync(cancellationToken);

                _logger.LogInformation(
                    "Transaction committed: TransactionId={TransactionId} SourceAccount={SourceAccount} DestAccount={DestAccount} Amount={Amount}",
                    transactionId, accountId, counterpartyId, amount);

                return new LedgerCommitResult(true, sourceBalanceAfter, destBalanceAfter);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                _logger.LogWarning(ex, "Concurrency conflict: TransactionId={TransactionId}", transactionId);
                throw new ConcurrencyException("Account balance was modified by another transaction", ex);
            }
            catch (InsufficientFundsException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Transaction failed: TransactionId={TransactionId}", transactionId);
                throw;
            }
        });
    }

    private async Task<AccountBalance> GetOrCreateAccountAsync(
        string accountId,
        string tenantId,
        string currency,
        CancellationToken cancellationToken)
    {
        var account = await _dbContext.AccountBalances
            .FirstOrDefaultAsync(a => a.AccountId == accountId, cancellationToken);

        if (account == null)
        {
            account = new AccountBalance
            {
                AccountId = accountId,
                TenantId = tenantId,
                Currency = currency,
                AvailableBalance = 0,
                PendingBalance = 0,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _dbContext.AccountBalances.Add(account);
        }

        return account;
    }
}

/// <summary>
/// Result of a ledger commit operation.
/// </summary>
/// <param name="Success">Whether the commit succeeded.</param>
/// <param name="SourceBalanceAfter">Source account balance after transaction.</param>
/// <param name="DestBalanceAfter">Destination account balance after transaction.</param>
public sealed record LedgerCommitResult(
    bool Success,
    decimal SourceBalanceAfter,
    decimal DestBalanceAfter);

/// <summary>
/// Exception thrown when account has insufficient funds.
/// </summary>
public sealed class InsufficientFundsException : Exception
{
    public string AccountId { get; }
    public decimal AvailableBalance { get; }
    public decimal RequestedAmount { get; }

    public InsufficientFundsException(string accountId, decimal available, decimal requested)
        : base($"Insufficient funds for account {accountId}: available {available:C}, requested {requested:C}")
    {
        AccountId = accountId;
        AvailableBalance = available;
        RequestedAmount = requested;
    }
}

/// <summary>
/// Exception thrown on optimistic locking conflict.
/// </summary>
public sealed class ConcurrencyException : Exception
{
    public ConcurrencyException(string message, Exception inner) : base(message, inner) { }
}