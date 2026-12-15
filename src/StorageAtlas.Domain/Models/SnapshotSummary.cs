namespace StorageAtlas.Domain.Models;

/// <summary>
/// Metadata describing a single saved scan snapshot in the offline catalog.
/// </summary>
public sealed record SnapshotSummary(
    long SnapshotId,
    string VolumeSerialNumber,
    string RootPath,
    DateTime ScannedAtUtc,
    long TotalSizeBytes,
    long FileCount,
    long DirectoryCount,
    int WarningCount,
    string VolumeLabel = "",
    string LastDriveLetter = "",
    string FileSystem = "");
