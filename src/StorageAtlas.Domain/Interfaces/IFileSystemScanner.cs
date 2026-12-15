using StorageAtlas.Domain.Models;

namespace StorageAtlas.Domain.Interfaces;

public interface IFileSystemScanner
{
    /// <summary>
    /// Asynchronously performs a read-only scan of the target drive or folder.
    /// Never follows ReparsePoints (symlinks/junctions) and never stops on access/IO errors.
    /// </summary>
    Task<ScanResult> ScanAsync(
        string rootPath,
        IProgress<ScanProgress>? progress = null,
        ScanOptions? options = null,
        CancellationToken cancellationToken = default);
}
