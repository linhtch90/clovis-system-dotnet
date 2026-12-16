namespace Clovis.Outbox;

using Clovis.Common.Domain;
using Clovis.Outbox.Entities;

/// <summary>
/// Publisher for transactional outbox events.
/// Must be called within the same transaction as the business logic.
/// </summary>
public interface ITransactionalOutboxPublisher
{
    /// <summary>
    /// Stages an outbox event in the current transaction.
    /// </summary>
    Task PublishAsync<TEvent>(
        TEvent @event,
        string eventType,
        string tenantId,
        string? correlationId = null,
        IdempotencyKey? idempotencyKey = null,
        string? partitionKey = null,
        CancellationToken cancellationToken = default)
        where TEvent : notnull;
}

/// <summary>
/// Default implementation of transactional outbox publisher using EF Core.
/// </summary>
public sealed class TransactionalOutboxPublisher : ITransactionalOutboxPublisher
{
    private readonly OutboxDbContext _dbContext;

    public TransactionalOutboxPublisher(OutboxDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task PublishAsync<TEvent>(
        TEvent @event,
        string eventType,
        string tenantId,
        string? correlationId = null,
        IdempotencyKey? idempotencyKey = null,
        string? partitionKey = null,
        CancellationToken cancellationToken = default)
        where TEvent : notnull
    {
        var json = System.Text.Json.JsonSerializer.Serialize(@event);

        var entity = new OutboxEventEntity
        {
            EventType = eventType,
            Payload = json,
            TenantId = tenantId,
            CorrelationId = correlationId ?? RequestContextHolder.Current.CorrelationId,
            IdempotencyKey = idempotencyKey?.Value ?? RequestContextHolder.Current.IdempotencyKey?.Value,
            PartitionKey = partitionKey
        };

        _dbContext.OutboxEvents.Add(entity);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}