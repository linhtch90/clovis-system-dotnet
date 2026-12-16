namespace Clovis.EdgeGateway.Configuration;

/// <summary>
/// Rate limiting configuration for the edge gateway.
/// </summary>
public sealed class RateLimitOptions
{
    public const string SectionName = "Clovis:EdgeGateway:RateLimit";

    public bool Enabled { get; init; } = true;
    public string RedisConnectionString { get; init; } = "localhost:6379";
    public int Database { get; init; } = 2;
    public string KeyPrefix { get; init; } = "clovis:ratelimit:";
    public int DefaultPermitLimit { get; init; } = 1000;
    public TimeSpan DefaultWindow { get; init; } = TimeSpan.FromMinutes(1);
    public bool EnableHeaders { get; init; } = true;
}