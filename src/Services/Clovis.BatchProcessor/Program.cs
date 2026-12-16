namespace Clovis.BatchProcessor;

using Clovis.BatchProcessor.Configuration;
using Clovis.BatchProcessor.Controllers;
using Clovis.BatchProcessor.Jobs;
using Clovis.BatchProcessor.Partitions;
using Clovis.BatchProcessor.Processors;
using Clovis.BatchProcessor.Readers;
using Clovis.BatchProcessor.Sagas;
using Clovis.BatchProcessor.Writers;
using Clovis.Observability;
using Clovis.Outbox;
using Hangfire;
using Hangfire.PostgreSql;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddEnvironmentVariables("CLovis_");

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi();

builder.Services.Configure<BatchProcessorOptions>(builder.Configuration.GetSection(BatchProcessorOptions.SectionName));

// Batch DbContext
builder.Services.AddDbContext<BatchDbContext>((sp, options) =>
{
    var config = sp.GetRequiredService<IOptions<BatchProcessorOptions>>().Value;
    options.UseNpgsql(config.ConnectionString, npgsql =>
    {
        npgsql.MigrationsHistoryTable("__ef_migrations_history", "public");
        npgsql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(5), null);
    });
});

// Saga DbContext
builder.Services.AddDbContext<SagaDbContext>((sp, options) =>
{
    var config = sp.GetRequiredService<IOptions<BatchProcessorOptions>>().Value;
    options.UseNpgsql(config.ConnectionString, npgsql =>
    {
        npgsql.MigrationsHistoryTable("__ef_migrations_history", "public");
    });
});

// MassTransit with Saga
builder.Services.AddMassTransit(x =>
{
    x.AddSagaStateMachine<EodSettlementSaga, EodSettlementState>()
        .EntityFrameworkRepository(r =>
        {
            r.ExistingDbContext<SagaDbContext>();
            r.LockStatementProvider = new PostgreSqlLockStatementProvider();
        });

    x.UsingInMemory((ctx, cfg) => cfg.ConfigureEndpoints(ctx));
});

// Hangfire
builder.Services.AddHangfire(config =>
{
    var options = builder.Configuration.GetSection(BatchProcessorOptions.SectionName).Get<BatchProcessorOptions>();
    config.UsePostgreSqlStorage(options?.Hangfire.ConnectionString ?? "Host=localhost;Database=clovis;Username=postgres;Password=postgres");
});

builder.Services.AddHangfireServer(options =>
{
    var config = builder.Configuration.GetSection(BatchProcessorOptions.SectionName).Get<BatchProcessorOptions>();
    options.WorkerCount = config?.Hangfire.WorkerCount ?? 8;
});

// HTTP Client for ingestion service
builder.Services.AddHttpClient("ingestion-service", client =>
{
    client.BaseAddress = new Uri("http://localhost:8081/");
    client.Timeout = TimeSpan.FromSeconds(30);
})
.AddHttpMessageHandler<CorrelationPropagationHandler>();

// Batch components
builder.Services.AddScoped<BucketRangePartitioner>();
builder.Services.AddScoped<BulkTransactionItemProcessor>();
builder.Services.AddScoped<BatchItemWriter>();
builder.Services.AddScoped<BatchJobOrchestrationService>();

// Keyset reader factory (created per partition)
builder.Services.AddTransient<Func<BatchPartition, KeysetStagingItemReader<BulkTransactionItem>>>(sp => partition =>
{
    var dbContext = sp.GetRequiredService<BatchDbContext>();
    var options = sp.GetRequiredService<IOptions<BatchProcessorOptions>>();
    var logger = sp.GetRequiredService<ILogger<KeysetStagingItemReader<BulkTransactionItem>>>();
    return new KeysetStagingItemReader<BulkTransactionItem>(dbContext, partition, json => JsonSerializer.Deserialize<BulkTransactionItem>(json)!, logger);
});

builder.Services.AddClovisObservability(builder.Configuration, "clovis-batch-processor");
builder.Services.AddClovisCaching(builder.Configuration);
builder.Services.AddClovisOutbox(builder.Configuration, x =>
{
    x.UsingInMemory((ctx, cfg) => cfg.ConfigureEndpoints(ctx));
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Hangfire Dashboard
var batchOptions = app.Services.GetRequiredService<IOptions<BatchProcessorOptions>>().Value;
if (batchOptions.Hangfire.EnableDashboard)
{
    app.UseHangfireDashboard(batchOptions.Hangfire.DashboardPath);
}

// Schedule recurring EOD job
RecurringJob.AddOrUpdate<IEodSettlementJob>(
    "eod-settlement",
    job => job.ExecuteAsync(CancellationToken.None),
    "0 15 * * *"); // 00:15 UTC

app.UseClovisObservability();
app.MapControllers();
app.MapHealthChecks("/health");

// Run migrations
using (var scope = app.Services.CreateScope())
{
    var batchDb = scope.ServiceProvider.GetRequiredService<BatchDbContext>();
    var sagaDb = scope.ServiceProvider.GetRequiredService<SagaDbContext>();
    await batchDb.Database.MigrateAsync();
    await sagaDb.Database.MigrateAsync();
}

app.Run();