namespace Clovis.LedgerService.Configuration;

/// <summary>
/// Configuration for the ledger service.
/// </summary>
public sealed class LedgerOptions
{
    public const string SectionName = "Clovis:LedgerService";

    public string ConnectionString { get; init; } = "Host=localhost;Database=clovis;Username=postgres;Password=postgres";
    public int MaxRetryCount { get; init; } = 3;
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(30);
}