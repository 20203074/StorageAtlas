namespace StorageAtlas.Domain.Models;

public sealed record CatalogSearchQuery(
    long? SnapshotId = null,
    string? NameContains = null,
    string? Extension = null,
    bool IncludeDirectories = false,
    int MaxResults = 500);

public sealed record CatalogFileEntry(
    long EntryId,
    long SnapshotId,
    string FullPath,
    string Name,
    string? Extension,
    bool IsDirectory,
    long SizeBytes,
    DateTime LastWriteTimeUtc,
    DateTime LastAccessTimeUtc,
    bool IsProtected);

public sealed record CatalogSaveProgress(
    long ProcessedEntriesCount,
    long TotalEntriesCount,
    string Stage)
{
    public double Percentage =>
        TotalEntriesCount > 0
            ? Math.Clamp((double)ProcessedEntriesCount / TotalEntriesCount * 100.0, 0.0, 100.0)
            : 0.0;
}
