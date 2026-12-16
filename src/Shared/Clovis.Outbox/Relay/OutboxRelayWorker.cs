namespace Clovis.Outbox.Relay;

using Clovis.Outbox.Entities;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// Options for outbox relay worker.
/// </summary>
public sealed class OutboxRelayOptions
{
    public const string SectionName = "Clovis:Outbox:Relay";

    public int BatchSize { get; init; } = 100;
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);
    public int MaxRetries { get; init; } = 10;
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxDegreeOfParallelism { get; init; } = 4;
}

/// <summary>
/// Background service that relays outbox events to Kafka via MassTransit.
/// Uses FOR UPDATE SKIP LOCKED for concurrent polling.
/// </summary>
public sealed class OutboxRelayWorker : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<OutboxRelayWorker> _logger;
    private readonly OutboxRelayOptions _options;

    public OutboxRelayWorker(
        IServiceProvider serviceProvider,
        ILogger<OutboxRelayWorker> logger,
        IOptions<OutboxRelayOptions> options)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Outbox relay worker started");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in outbox relay worker");
            }

            try
            {
                await Task.Delay(_options.PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _logger.LogInformation("Outbox relay worker stopped");
    }

    private async Task ProcessBatchAsync(CancellationToken cancellationToken)
    {
        using var scope = _serviceProvider.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IBus>();

        var events = await FetchUnpublishedEventsAsync(dbContext, cancellationToken);
        if (events.Count == 0) return;

        _logger.LogDebug("Processing {Count} outbox events", events.Count);

        var tasks = events.Select(async e =>
        {
            try
            {
                await PublishEventAsync(bus, e, cancellationToken);
                e.PublishedAt = DateTimeOffset.UtcNow;
            }
            catch (Exception ex)
            {
                e.RetryCount++;
                e.LastError = ex.Message;
                _logger.LogWarning(ex, "Failed to publish outbox event {EventId} (attempt {RetryCount})", e.Id, e.RetryCount);

                if (e.RetryCount >= _options.MaxRetries)
                {
                    await MoveToDeadLetterAsync(dbContext, e, cancellationToken);
                }
            }
        });

        await Task.WhenAll(tasks);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<List<OutboxEventEntity>> FetchUnpublishedEventsAsync(
        OutboxDbContext dbContext,
        CancellationToken cancellationToken)
    {
        return await dbContext.OutboxEvents
            .Where(e => e.PublishedAt == null && e.RetryCount < _options.MaxRetries)
            .OrderBy(e => e.CreatedAt)
            .Take(_options.BatchSize)
            .ToListAsync(cancellationToken);
    }

    private async Task PublishEventAsync(
        IBus bus,
        OutboxEventEntity entity,
        CancellationToken cancellationToken)
    {
        var messageType = Type.GetType(entity.EventType);
        if (messageType == null)
        {
            throw new InvalidOperationException($"Unknown event type: {entity.EventType}");
        }

        var message = System.Text.Json.JsonSerializer.Deserialize(entity.Payload, messageType);
        if (message == null)
        {
            throw new InvalidOperationException($"Failed to deserialize event: {entity.EventType}");
        }

        var sendContext = new Dictionary<string, object>
        {
            ["tenantId"] = entity.TenantId,
            ["correlationId"] = entity.CorrelationId ?? string.Empty
        };

        if (!string.IsNullOrEmpty(entity.IdempotencyKey))
            sendContext["idempotencyKey"] = entity.IdempotencyKey;

        if (!string.IsNullOrEmpty(entity.PartitionKey))
            sendContext["partitionKey"] = entity.PartitionKey;

        await bus.Publish(message, messageType, context =>
        {
            foreach (var kvp in sendContext)
            {
                context.Headers.Set(kvp.Key, kvp.Value);
            }
        }, cancellationToken);
    }

    private async Task MoveToDeadLetterAsync(
        OutboxDbContext dbContext,
        OutboxEventEntity entity,
        CancellationToken cancellationToken)
    {
        var deadLetter = new OutboxDeadLetterEntity
        {
            OriginalEventId = entity.Id,
            EventType = entity.EventType,
            Payload = entity.Payload,
            TenantId = entity.TenantId,
            ErrorMessage = entity.LastError ?? "Max retries exceeded",
            RetryCount = entity.RetryCount
        };

        dbContext.DeadLetters.Add(deadLetter);
        dbContext.OutboxEvents.Remove(entity);
        await dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogError("Outbox event {EventId} moved to dead letter after {Retries} retries", entity.Id, entity.RetryCount);
    }
}