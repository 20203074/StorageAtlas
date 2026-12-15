using StorageAtlas.Domain.Models;

namespace StorageAtlas.Domain.Interfaces;

/// <summary>
/// Moves files or directories safely to the Windows Recycle Bin.
/// Permanent deletion is strictly forbidden.
/// </summary>
public interface IFileDeleter
{
    Task<DeleteItemResult> MoveToRecycleBinAsync(
        string fullPath,
        long knownSizeBytes = 0,
        CancellationToken cancellationToken = default);
}
