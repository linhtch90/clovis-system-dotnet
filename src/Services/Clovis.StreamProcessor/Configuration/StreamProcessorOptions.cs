using Cassandra;
using Confluent.Kafka;

namespace Clovis.StreamProcessor.Configuration;

/// <summary>
/// Configuration for the stream processor.
/// </summary>
public sealed class StreamProcessorOptions
{
    public const string SectionName = "Clovis:StreamProcessor";

    public KafkaConsumerOptions Kafka { get; init; } = new();
    public MicroBatchOptions MicroBatch { get; init; } = new();
    public ClickHouseSinkOptions ClickHouse { get; init; } = new();
    public ScyllaDBSinkOptions ScyllaDB { get; init; } = new();
    public RedisInvalidationOptions RedisInvalidation { get; init; } = new();
    public DeadLetterOptions DeadLetter { get; init; } = new();
}

/// <summary>
/// Kafka consumer configuration.
/// </summary>
public sealed class KafkaConsumerOptions
{
    public string BootstrapServers { get; init; } = "localhost:9092";
    public string GroupId { get; init; } = "clovis-stream-processor";
    public string Topic { get; init; } = "clovis.transactions.validated";
    public string DeadLetterTopic { get; init; } = "clovis.dlq";
    public int MaxPollRecords { get; init; } = 500;
    public TimeSpan MaxPollInterval { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan SessionTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public AutoOffsetReset AutoOffsetReset { get; init; } = AutoOffsetReset.Earliest;
    public bool EnableAutoCommit { get; init; } = false;
}

/// <summary>
/// Micro-batch configuration (equivalent to Java 25 Gatherers.windowFixed(100)).
/// </summary>
public sealed class MicroBatchOptions
{
    public int BatchSize { get; init; } = 100;
    public TimeSpan BatchTimeout { get; init; } = TimeSpan.FromMilliseconds(100);
    public int MaxConcurrentBatches { get; init; } = 4;
}

/// <summary>
/// ClickHouse HTTP sink configuration.
/// </summary>
public sealed class ClickHouseSinkOptions
{
    public string ConnectionString { get; init; } = "http://localhost:8123";
    public string Database { get; init; } = "clovis";
    public string Table { get; init; } = "validated_transactions";
    public int BatchSize { get; init; } = 1000;
    public TimeSpan FlushInterval { get; init; } = TimeSpan.FromSeconds(5);
    public int HttpTimeoutSeconds { get; init; } = 30;
}

/// <summary>
/// ScyllaDB CQL sink configuration.
/// </summary>
public sealed class ScyllaDBSinkOptions
{
    public string ContactPoints { get; init; } = "localhost:9042";
    public string Username { get; init; } = "cassandra";
    public string Password { get; init; } = "cassandra";
    public string Keyspace { get; init; } = "clovis";
    public string Table { get; init; } = "telemetry_by_tenant_day";
    public int BatchSize { get; init; } = 100;
    public ConsistencyLevel WriteConsistency { get; init; } = ConsistencyLevel.LocalQuorum;
}

/// <summary>
/// Redis cache invalidation configuration.
/// </summary>
public sealed class RedisInvalidationOptions
{
    public string ConnectionString { get; init; } = "localhost:6379";
    public int Database { get; init; } = 0;
    public string Channel { get; init; } = "clovis:cache:invalidation";
}

/// <summary>
/// Dead letter queue configuration.
/// </summary>
public sealed class DeadLetterOptions
{
    public bool Enabled { get; init; } = true;
    public string Topic { get; init; } = "clovis.dlq";
    public int MaxRetries { get; init; } = 3;
}