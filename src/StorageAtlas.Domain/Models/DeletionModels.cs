namespace StorageAtlas.Domain.Models;

public enum DeleteItemStatus
{
    MovedToRecycleBin = 0,
    BlockedProtectedPath = 1,
    NotFound = 2,
    AccessDenied = 3,
    IoError = 4,
    Failed = 5
}

public sealed record DeleteTarget(string FullPath, long SizeBytes);

public sealed record DeleteRequest(
    IReadOnlyList<DeleteTarget> Targets,
    string? VolumeSerialNumber = null);

public sealed record DeleteItemResult(
    string FullPath,
    long SizeBytes,
    DeleteItemStatus Status,
    string Reason)
{
    public bool Succeeded => Status == DeleteItemStatus.MovedToRecycleBin;
}

public sealed class DeleteBatchResult
{
    public DeleteBatchResult(IReadOnlyList<DeleteItemResult> results, DateTime completedAtUtc)
    {
        Results = results ?? throw new ArgumentNullException(nameof(results));
        CompletedAtUtc = completedAtUtc;

        int succeeded = 0;
        int blocked = 0;
        int failed = 0;
        long reclaimed = 0;
        var deletedPaths = new List<string>();

        for (int i = 0; i < results.Count; i++)
        {
            DeleteItemResult item = results[i];
            if (item.Status == DeleteItemStatus.MovedToRecycleBin)
            {
                succeeded++;
                reclaimed += Math.Max(0L, item.SizeBytes);
                deletedPaths.Add(item.FullPath);
            }
            else if (item.Status == DeleteItemStatus.BlockedProtectedPath)
            {
                blocked++;
            }
            else
            {
                failed++;
            }
        }

        SucceededCount = succeeded;
        BlockedProtectedCount = blocked;
        FailedCount = failed;
        ReclaimedBytes = reclaimed;
        DeletedPaths = deletedPaths;
    }

    public IReadOnlyList<DeleteItemResult> Results { get; }
    public int SucceededCount { get; }
    public int BlockedProtectedCount { get; }
    public int FailedCount { get; }
    public long ReclaimedBytes { get; }
    public IReadOnlyList<string> DeletedPaths { get; }
    public DateTime CompletedAtUtc { get; }
}

public sealed record DeletionLogEntry(
    long LogId,
    DateTime DeletedAtUtc,
    string FullPath,
    long SizeBytes,
    string VolumeSerialNumber,
    DeleteItemStatus Status,
    string Reason);

public sealed record DeleteProgress(
    int ProcessedCount,
    int TotalCount,
    string CurrentPath,
    int SucceededCount,
    int FailedOrBlockedCount);
