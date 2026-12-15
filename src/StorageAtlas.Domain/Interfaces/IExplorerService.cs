namespace StorageAtlas.Domain.Interfaces;

public interface IExplorerService
{
    /// <summary>
    /// Opens the target file (selected in parent folder) or directory in Windows Explorer.
    /// Returns false with a user-friendly error message without throwing if the path is missing or offline.
    /// </summary>
    bool TryOpenInExplorer(string fullPath, bool isDirectory, out string? errorMessage);
}
