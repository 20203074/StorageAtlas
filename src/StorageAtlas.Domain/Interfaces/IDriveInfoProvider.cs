using StorageAtlas.Domain.Models;

namespace StorageAtlas.Domain.Interfaces;

public interface IDriveInfoProvider
{
    /// <summary>
    /// Returns currently connected internal and external storage volumes.
    /// </summary>
    IReadOnlyList<VolumeInfo> GetAvailableVolumes();

    /// <summary>
    /// Resolves volume information for the specified file system path, if available.
    /// </summary>
    VolumeInfo? GetVolumeForPath(string path);
}
