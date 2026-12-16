namespace Clovis.StreamProcessor.Consumer;

using Clovis.Common.Domain;
using Clovis.StreamProcessor.Configuration;
using Clovis.Observability;
using Confluent.Kafka;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Text.Json;

/// <summary>
/// Kafka consumer that reads validated transaction events and processes them in micro-batches.
/// </summary>
public sealed class ValidatedTransactionConsumer : BackgroundService
{
    private readonly IConsumer<string, string> _consumer;
    private readonly IProducer<string, string> _dlqProducer;
    private readonly StreamProcessorOptions _options;
    private readonly MicroBatchProcessor<ValidatedTransactionEvent> _microBatchProcessor;
    private readonly ILogger<ValidatedTransactionConsumer> _logger;
    private readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

    public ValidatedTransactionConsumer(
        IOptions<StreamProcessorOptions> options,
        MicroBatchProcessor<ValidatedTransactionEvent> microBatchProcessor,
        ILogger<ValidatedTransactionConsumer> logger)
    {
        _options = options.Value;
        _microBatchProcessor = microBatchProcessor;
        _logger = logger;

        var kafkaConfig = new ConsumerConfig
        {
            BootstrapServers = _options.Kafka.BootstrapServers,
            GroupId = _options.Kafka.GroupId,
            AutoOffsetReset = _options.Kafka.AutoOffsetReset,
            EnableAutoCommit = _options.Kafka.EnableAutoCommit,
            MaxPollIntervalMs = (int)_options.Kafka.MaxPollInterval.TotalMilliseconds,
            SessionTimeoutMs = (int)_options.Kafka.SessionTimeout.TotalMilliseconds,
            MaxPollRecords = _options.Kafka.MaxPollRecords,
            EnablePartitionEof = true
        };
        _consumer = new ConsumerBuilder<string, string>(kafkaConfig).Build();

        var producerConfig = new ProducerConfig
        {
            BootstrapServers = _options.Kafka.BootstrapServers,
            Acks = Acks.All,
            EnableIdempotence = true
        };
        _dlqProducer = new ProducerBuilder<string, string>(producerConfig).Build();

        _consumer.Subscribe(_options.Kafka.Topic);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Stream processor started: Topic={Topic} GroupId={GroupId}", 
            _options.Kafka.Topic, _options.Kafka.GroupId);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var consumeResult = _consumer.Consume(stoppingToken);

                if (consumeResult.IsPartitionEOF)
                {
                    continue;
                }

                var eventJson = consumeResult.Message.Value;
                var @event = JsonSerializer.Deserialize<ValidatedTransactionEvent>(eventJson, _jsonOptions);

                if (@event != null)
                {
                    await _microBatchProcessor.WriteAsync(@event, stoppingToken);
                }
                else
                {
                    _logger.LogWarning("Failed to deserialize event: {EventJson}", eventJson);
                    await SendToDeadLetterAsync(eventJson, "Deserialization failed", stoppingToken);
                }

                // Commit offset after successful processing
                _consumer.Commit(consumeResult);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (ConsumeException ex)
            {
                _logger.LogError(ex, "Kafka consume error");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error in stream processor");
            }
        }

        _logger.LogInformation("Stream processor stopping");
    }

    private async Task SendToDeadLetterAsync(string eventJson, string error, CancellationToken cancellationToken)
    {
        if (!_options.DeadLetter.Enabled) return;

        try
        {
            var dlqEvent = new
            {
                OriginalEvent = JsonSerializer.Deserialize<object>(eventJson),
                Error = error,
                FailedAt = DateTimeOffset.UtcNow,
                Topic = _options.Kafka.Topic
            };

            await _dlqProducer.ProduceAsync(_options.DeadLetter.Topic, new Message<string, string>
            {
                Key = Guid.NewGuid().ToString("N"),
                Value = JsonSerializer.Serialize(dlqEvent)
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send to dead letter queue");
        }
    }

    public override void Dispose()
    {
        _consumer?.Close();
        _consumer?.Dispose();
        _dlqProducer?.Flush(TimeSpan.FromSeconds(5));
        _dlqProducer?.Dispose();
        base.Dispose();
    }
}