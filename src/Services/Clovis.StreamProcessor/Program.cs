using Clovis.Common.Domain;
using Clovis.StreamProcessor.Configuration;
using Clovis.StreamProcessor.Consumer;
using Clovis.StreamProcessor.Sinks;
using Clovis.Observability;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Confluent.Kafka;
using StackExchange.Redis;
using System.Net.Http;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddEnvironmentVariables("CLovis_");

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi();

builder.Services.Configure<StreamProcessorOptions>(builder.Configuration.GetSection(StreamProcessorOptions.SectionName));

// Kafka Consumer
builder.Services.AddSingleton<IConsumer<string, string>>(sp =>
{
    var options = sp.GetRequiredService<IOptions<StreamProcessorOptions>>().Value;
    var config = new ConsumerConfig
    {
        BootstrapServers = options.Kafka.BootstrapServers,
        GroupId = options.Kafka.GroupId,
        AutoOffsetReset = options.Kafka.AutoOffsetReset,
        EnableAutoCommit = options.Kafka.EnableAutoCommit,
        MaxPollIntervalMs = (int)options.Kafka.MaxPollInterval.TotalMilliseconds,
        SessionTimeoutMs = (int)options.Kafka.SessionTimeout.TotalMilliseconds
    };
    return new ConsumerBuilder<string, string>(config).Build();
});

// Kafka DLQ Producer
builder.Services.AddSingleton<IProducer<string, string>>(sp =>
{
    var options = sp.GetRequiredService<IOptions<StreamProcessorOptions>>().Value;
    var config = new ProducerConfig
    {
        BootstrapServers = options.Kafka.BootstrapServers,
        Acks = Acks.All,
        EnableIdempotence = true
    };
    return new ProducerBuilder<string, string>(config).Build();
});

// Redis for cache invalidation
builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
{
    var options = sp.GetRequiredService<IOptions<StreamProcessorOptions>>().Value;
    var config = ConfigurationOptions.Parse(options.RedisInvalidation.ConnectionString);
    config.DefaultDatabase = options.RedisInvalidation.Database;
    config.AbortOnConnectFail = false;
    return ConnectionMultiplexer.Connect(config);
});

// HTTP Client for ClickHouse
builder.Services.AddHttpClient<ClickHouseHttpSinkClient>(client =>
{
    var options = builder.Configuration.GetSection(StreamProcessorOptions.SectionName).Get<StreamProcessorOptions>();
    client.BaseAddress = new Uri(options?.ClickHouse.ConnectionString ?? "http://localhost:8123/");
    client.Timeout = TimeSpan.FromSeconds(options?.ClickHouse.HttpTimeoutSeconds ?? 30);
});

// Sinks
builder.Services.AddSingleton<ClickHouseHttpSinkClient>();
builder.Services.AddSingleton<ScyllaCqlTelemetrySinkClient>();
builder.Services.AddSingleton<RedisCacheInvalidationPublisher>();
builder.Services.AddSingleton<PolyglotAnalyticsSink>();

// Micro-batch processor
builder.Services.AddSingleton<MicroBatchProcessor<ValidatedTransactionEvent>>(sp =>
{
    var options = sp.GetRequiredService<IOptions<StreamProcessorOptions>>().Value;
    var sink = sp.GetRequiredService<PolyglotAnalyticsSink>();
    
    return new MicroBatchProcessor<ValidatedTransactionEvent>(
        Options.Create(options.MicroBatch),
        async (batch, ct) => await sink.ProcessBatchAsync(batch, ct));
});

// Consumer
builder.Services.AddHostedService<ValidatedTransactionConsumer>();

builder.Services.AddClovisObservability(builder.Configuration, "clovis-stream-processor");

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseClovisObservability();
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();