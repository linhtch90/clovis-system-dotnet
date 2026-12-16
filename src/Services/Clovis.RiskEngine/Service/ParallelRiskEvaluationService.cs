namespace Clovis.RiskEngine.Service;

using Clovis.Common.Domain;
using Clovis.Observability.Middleware;
using Clovis.RiskEngine.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using System.Diagnostics;

/// <summary>
/// Parallel risk evaluation service using structured concurrency.
/// Runs 3 checks concurrently: Velocity (Redis), Rules (Caffeine L1), Anomaly (heuristic).
/// </summary>
public sealed class ParallelRiskEvaluationService
{
    private readonly IDatabase _velocityDb;
    private readonly IMemoryCache _ruleCache;
    private readonly RiskEngineOptions _options;
    private readonly ILogger<ParallelRiskEvaluationService> _logger;

    public ParallelRiskEvaluationService(
        IConnectionMultiplexer redis,
        IMemoryCache memoryCache,
        IOptions<RiskEngineOptions> options,
        ILogger<ParallelRiskEvaluationService> logger)
    {
        var opts = options.Value;
        _velocityDb = redis.GetDatabase(opts.VelocityCheck.Database);
        _ruleCache = memoryCache;
        _options = opts;
        _logger = logger;
    }

    /// <summary>
    /// Evaluates risk by running 3 checks in parallel with a shared deadline.
    /// </summary>
    public async Task<RiskDecision> EvaluateAsync(
        RiskEvaluationRequest request,
        CancellationToken cancellationToken = default)
    {
        var deadline = _options.Parallel.Deadline;
        var correlationId = RequestContextHolder.Current.CorrelationId;

        using var activity = ActivitySourceProvider.Source.StartActivity("risk.evaluate", ActivityKind.Internal);
        activity?.SetTag("account_id", request.AccountId);
        activity?.SetTag("amount", request.Amount);
        activity?.SetTag("deadline_ms", deadline.TotalMilliseconds);

        var tasks = new List<Func<CancellationToken, Task<RiskCheckResult>>>();

        if (_options.VelocityCheck.Enabled)
        {
            tasks.Add(ct => CheckVelocityAsync(request, ct));
        }

        if (_options.RuleEngine.Enabled)
        {
            tasks.Add(ct => CheckRulesAsync(request, ct));
        }

        if (_options.AnomalyScorer.Enabled)
        {
            tasks.Add(ct => CheckAnomalyAsync(request, ct));
        }

        var results = await StructuredTaskScope.RunAllAsync(tasks, deadline, cancellationToken);

        return AggregateResults(results, request);
    }

    private async Task<RiskCheckResult> CheckVelocityAsync(
        RiskEvaluationRequest request,
        CancellationToken cancellationToken)
    {
        var key = $"{_options.VelocityCheck.KeyPrefix}{request.AccountId}";
        var window = TimeSpan.FromSeconds(request.VelocityWindowSeconds);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var windowStart = now - (long)window.TotalMilliseconds;

        var pipeline = _velocityDb.CreateBatch();
        _ = pipeline.SortedSetRemoveRangeByScoreAsync(key, 0, windowStart);
        _ = pipeline.SortedSetAddAsync(key, $"{now}:{request.Amount}", now);
        _ = pipeline.SortedSetLengthAsync(key);
        _ = pipeline.KeyExpireAsync(key, window.Add(TimeSpan.FromSeconds(10)));
        pipeline.Execute();

        var count = await _velocityDb.SortedSetLengthAsync(key);
        var totalAmount = await _velocityDb.SortedSetRangeByScoreWithScoresAsync(key);
        var sum = totalAmount.Sum(x => (decimal)x.Score);

        var limit = _options.VelocityCheck.DefaultLimit;
        var utilization = limit > 0 ? (double)sum / (double)limit : 0;
        var score = Math.Min(1.0, utilization);

        var factors = new List<string>();
        if (count > 10) factors.Add($"High velocity: {count} txns in window");
        if (sum > limit) factors.Add($"Amount exceeds limit: {sum:C} > {limit:C}");

        return new RiskCheckResult(
            Name: "velocity",
            Score: score,
            Factors: factors,
            Passed: score < 0.8);
    }

    private Task<RiskCheckResult> CheckRulesAsync(
        RiskEvaluationRequest request,
        CancellationToken cancellationToken)
    {
        var cacheKey = $"rules:{request.AccountId[..Math.Min(8, request.AccountId.Length)]}";

        if (!_ruleCache.TryGetValue(cacheKey, out RiskRuleSet? ruleSet))
        {
            ruleSet = new RiskRuleSet
            {
                MaxAmount = 50000,
                AllowedRegions = ["US-EAST", "US-WEST", "EU-CENTRAL", "APAC"],
                BlockedDevices = new HashSet<string>(),
                RequireKnownDevice = true
            };
            _ruleCache.Set(cacheKey, ruleSet, _options.RuleEngine.CacheTtl);
        }

        var factors = new List<string>();
        var score = 0.0;

        if (request.Amount > ruleSet!.MaxAmount)
        {
            score = Math.Max(score, 0.9);
            factors.Add($"Amount exceeds maximum: {request.Amount:C} > {ruleSet!.MaxAmount:C}");
        }

        if (!ruleSet!.AllowedRegions.Contains(request.Region))
        {
            score = Math.Max(score, 0.7);
            factors.Add($"Region not allowed: {request.Region}");
        }

        if (ruleSet!.RequireKnownDevice && ruleSet!.BlockedDevices.Contains(request.DeviceFingerprint))
        {
            score = Math.Max(score, 0.8);
            factors.Add($"Device fingerprint blocked: {request.DeviceFingerprint}");
        }

        return Task.FromResult(new RiskCheckResult(
            Name: "rules",
            Score: score,
            Factors: factors,
            Passed: score < 0.5));
    }

    private Task<RiskCheckResult> CheckAnomalyAsync(
        RiskEvaluationRequest request,
        CancellationToken cancellationToken)
    {
        var factors = new List<string>();
        var score = 0.0;

        if (request.Amount > _options.AnomalyScorer.HighAmountThreshold)
        {
            score += 0.2;
            factors.Add($"High amount: {request.Amount:C} > {_options.AnomalyScorer.HighAmountThreshold:C}");
        }

        if (request.Region.StartsWith("HIGH-RISK", StringComparison.OrdinalIgnoreCase))
        {
            score += _options.AnomalyScorer.RegionRiskMultiplier * 0.1;
            factors.Add($"High-risk region: {request.Region}");
        }

        if (request.DeviceFingerprint.Contains("unknown", StringComparison.OrdinalIgnoreCase))
        {
            score += _options.AnomalyScorer.UnknownDevicePenalty;
            factors.Add($"Unknown device: {request.DeviceFingerprint}");
        }

        score = Math.Min(1.0, score);

        return Task.FromResult(new RiskCheckResult(
            Name: "anomaly",
            Score: score,
            Factors: factors,
            Passed: score < 0.4));
    }

    private RiskDecision AggregateResults(RiskCheckResult[] results, RiskEvaluationRequest request)
    {
        var allFactors = results.SelectMany(r => r.Factors).ToList();
        var maxScore = results.Max(r => r.Score);
        var anyFailed = results.Any(r => !r.Passed);

        _logger.LogInformation(
            "Risk evaluation complete: CorrelationId={CorrelationId} AccountId={AccountId} MaxScore={MaxScore} Checks={Checks}",
            RequestContextHolder.Current.CorrelationId, request.AccountId, maxScore, results.Length);

        if (anyFailed || maxScore >= 0.8)
        {
            return new RiskDecision.Rejected(maxScore, allFactors);
        }

        if (maxScore >= 0.4)
        {
            return new RiskDecision.ManualReviewRequired(maxScore, allFactors);
        }

        return new RiskDecision.Approved(maxScore, allFactors);
    }
}

/// <summary>
/// Result of a single risk check.
/// </summary>
/// <param name="Name">Check name.</param>
/// <param name="Score">Risk score (0.0 - 1.0).</param>
/// <param name="Factors">Contributing factors.</param>
/// <param name="Passed">Whether the check passed.</param>
public sealed record RiskCheckResult(
    string Name,
    double Score,
    IReadOnlyList<string> Factors,
    bool Passed);

/// <summary>
/// Cached rule set for tenant/account.
/// </summary>
public sealed class RiskRuleSet
{
    public decimal MaxAmount { get; set; } = 50000;
    public List<string> AllowedRegions { get; set; } = new();
    public HashSet<string> BlockedDevices { get; set; } = new();
    public bool RequireKnownDevice { get; set; } = true;
}