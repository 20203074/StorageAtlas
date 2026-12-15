using System.Security;
using StorageAtlas.Application.Models;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;

namespace StorageAtlas.Application.Services;

/// <summary>
/// Coordinates safe Recycle Bin deletion workflow:
/// Protected path filtering -> Recycle Bin move -> SQLite audit logging -> batch result.
/// </summary>
public sealed class StorageCleanupService : IStorageCleanupService
{
    private readonly IFileDeleter _fileDeleter;
    private readonly IProtectedPathPolicy _protectedPathPolicy;
    private readonly IDeletionLogRepository _deletionLogRepository;
    private readonly IDriveInfoProvider? _driveInfoProvider;

    public StorageCleanupService(
        IFileDeleter fileDeleter,
        IProtectedPathPolicy protectedPathPolicy,
        IDeletionLogRepository deletionLogRepository,
        IDriveInfoProvider? driveInfoProvider = null)
    {
        _fileDeleter = fileDeleter ?? throw new ArgumentNullException(nameof(fileDeleter));
        _protectedPathPolicy = protectedPathPolicy ?? throw new ArgumentNullException(nameof(protectedPathPolicy));
        _deletionLogRepository = deletionLogRepository ?? throw new ArgumentNullException(nameof(deletionLogRepository));
        _driveInfoProvider = driveInfoProvider;
    }

    public DeletePreview PrepareDeletePreview(IReadOnlyList<DeleteTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allowed = new List<DeleteTarget>();
        var blocked = new List<DeleteTarget>();
        long totalReclaimable = 0;

        for (int i = 0; i < targets.Count; i++)
        {
            DeleteTarget target = targets[i];
            if (string.IsNullOrWhiteSpace(target.FullPath))
            {
                continue;
            }

            string normalizedKey = target.FullPath.Trim();
            if (!seen.Add(normalizedKey))
            {
                continue;
            }

            if (_protectedPathPolicy.IsProtected(normalizedKey))
            {
                blocked.Add(target);
            }
            else
            {
                allowed.Add(target);
                totalReclaimable += Math.Max(0L, target.SizeBytes);
            }
        }

        return new DeletePreview(allowed, blocked, totalReclaimable);
    }

    public async Task<DeleteBatchResult> MoveToRecycleBinAsync(
        DeleteRequest request,
        IProgress<DeleteProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        List<DeleteTarget> deduplicatedTargets = DeduplicateTargets(request.Targets);
        if (deduplicatedTargets.Count == 0)
        {
            return new DeleteBatchResult(Array.Empty<DeleteItemResult>(), DateTime.UtcNow);
        }

        var results = new List<DeleteItemResult>(deduplicatedTargets.Count);
        var logEntries = new List<DeletionLogEntry>(deduplicatedTargets.Count);
        var volumeSerialCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        int succeededCount = 0;
        int failedOrBlockedCount = 0;

        try
        {
            for (int i = 0; i < deduplicatedTargets.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                DeleteTarget target = deduplicatedTargets[i];
                DeleteItemResult itemResult;

                if (_protectedPathPolicy.IsProtected(target.FullPath))
                {
                    itemResult = new DeleteItemResult(
                        FullPath: target.FullPath,
                        SizeBytes: Math.Max(0L, target.SizeBytes),
                        Status: DeleteItemStatus.BlockedProtectedPath,
                        Reason: "보호 경로 정책에 의해 삭제가 차단되었습니다.");
                }
                else
                {
                    itemResult = await ExecuteSingleDeleteSafelyAsync(target, cancellationToken).ConfigureAwait(false);
                }

                results.Add(itemResult);

                if (itemResult.Succeeded)
                {
                    succeededCount++;
                }
                else
                {
                    failedOrBlockedCount++;
                }

                string volumeSerial = ResolveVolumeSerial(request.VolumeSerialNumber, itemResult.FullPath, volumeSerialCache);
                logEntries.Add(new DeletionLogEntry(
                    LogId: 0,
                    DeletedAtUtc: DateTime.UtcNow,
                    FullPath: itemResult.FullPath,
                    SizeBytes: itemResult.SizeBytes,
                    VolumeSerialNumber: volumeSerial,
                    Status: itemResult.Status,
                    Reason: itemResult.Reason));

                progress?.Report(new DeleteProgress(
                    ProcessedCount: i + 1,
                    TotalCount: deduplicatedTargets.Count,
                    CurrentPath: itemResult.FullPath,
                    SucceededCount: succeededCount,
                    FailedOrBlockedCount: failedOrBlockedCount));
            }
        }
        finally
        {
            // Persist audit logs for every processed entry even if cancellation occurred mid-batch.
            if (logEntries.Count > 0)
            {
                await _deletionLogRepository.AppendLogsAsync(logEntries, CancellationToken.None).ConfigureAwait(false);
            }
        }

        return new DeleteBatchResult(results, DateTime.UtcNow);
    }

    public Task<IReadOnlyList<DeletionLogEntry>> GetDeletionLogsAsync(
        int maxCount = 500,
        CancellationToken cancellationToken = default)
    {
        return _deletionLogRepository.GetRecentLogsAsync(maxCount, cancellationToken);
    }

    private async Task<DeleteItemResult> ExecuteSingleDeleteSafelyAsync(
        DeleteTarget target,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _fileDeleter
                .MoveToRecycleBinAsync(target.FullPath, target.SizeBytes, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return new DeleteItemResult(target.FullPath, Math.Max(0L, target.SizeBytes), DeleteItemStatus.AccessDenied, ex.Message);
        }
        catch (FileNotFoundException ex)
        {
            return new DeleteItemResult(target.FullPath, Math.Max(0L, target.SizeBytes), DeleteItemStatus.NotFound, ex.Message);
        }
        catch (DirectoryNotFoundException ex)
        {
            return new DeleteItemResult(target.FullPath, Math.Max(0L, target.SizeBytes), DeleteItemStatus.NotFound, ex.Message);
        }
        catch (IOException ex)
        {
            return new DeleteItemResult(target.FullPath, Math.Max(0L, target.SizeBytes), DeleteItemStatus.IoError, ex.Message);
        }
        catch (Exception ex)
        {
            return new DeleteItemResult(target.FullPath, Math.Max(0L, target.SizeBytes), DeleteItemStatus.Failed, ex.Message);
        }
    }

    private string ResolveVolumeSerial(
        string? explicitVolumeSerial,
        string fullPath,
        Dictionary<string, string> cache)
    {
        if (!string.IsNullOrWhiteSpace(explicitVolumeSerial))
        {
            return explicitVolumeSerial.Trim();
        }

        if (_driveInfoProvider is null)
        {
            return string.Empty;
        }

        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            return string.Empty;
        }

        if (cache.TryGetValue(root, out string? cached))
        {
            return cached;
        }

        string resolved = _driveInfoProvider.GetVolumeForPath(root)?.VolumeSerialNumber ?? string.Empty;
        cache[root] = resolved;
        return resolved;
    }

    private static List<DeleteTarget> DeduplicateTargets(IReadOnlyList<DeleteTarget> targets)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<DeleteTarget>(targets.Count);

        for (int i = 0; i < targets.Count; i++)
        {
            DeleteTarget target = targets[i];
            if (string.IsNullOrWhiteSpace(target.FullPath))
            {
                continue;
            }

            string trimmed = target.FullPath.Trim();
            if (seen.Add(trimmed))
            {
                list.Add(target with { FullPath = trimmed });
            }
        }

        return list;
    }
}
