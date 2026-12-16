namespace Clovis.BatchProcessor.Jobs;

using Clovis.Common.Domain;

/// <summary>
/// EOD Settlement job interface for Hangfire scheduling.
/// </summary>
public interface IEodSettlementJob
{
    Task ExecuteAsync(CancellationToken cancellationToken);
}

/// <summary>
/// EOD Settlement job implementation.
/// </summary>
public sealed class EodSettlementJob : IEodSettlementJob
{
    private readonly BatchJobOrchestrationService _orchestration;
    private readonly ILogger<EodSettlementJob> _logger;

    public EodSettlementJob(
        BatchJobOrchestrationService orchestration,
        ILogger<EodSettlementJob> logger)
    {
        _orchestration = orchestration;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Executing scheduled EOD settlement job");

        var request = new BatchJobLaunchRequest(
            JobName: "dailySettlementReconciliationJob",
            Parameters: new Dictionary<string, string>
            {
                ["settlementDate"] = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)).ToString()
            },
            RequestedBy: "hangfire-scheduler");

        var result = await _orchestration.LaunchEodSettlementJobAsync(request, cancellationToken);

        _logger.LogInformation("EOD settlement job completed: ExecutionId={ExecutionId} Status={Status}", result.ExecutionId, result.Status);
    }
}