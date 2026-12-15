namespace StorageAtlas.Domain.Models;

public sealed record ScanOptions
{
    public static ScanOptions Default { get; } = new();

    /// <summary>
    /// Minimum interval between progress reports to avoid flooding UI dispatchers.
    /// </summary>
    public TimeSpan ProgressReportInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Maximum number of warning records kept in memory while keeping exact counts.
    /// </summary>
    public int MaxRecordedWarnings { get; init; } = 10_000;
}
