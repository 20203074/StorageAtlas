using System.IO;
using System.Text.RegularExpressions;
using StorageAtlas.Domain.Models;
using StorageAtlas.Infrastructure.Drives;

namespace StorageAtlas.Tests;

public sealed class WindowsDriveInfoProviderTests
{
    private static readonly Regex VolumeSerialPattern = new("^[0-9A-F]{4}-[0-9A-F]{4}$", RegexOptions.Compiled);

    [Fact]
    public void GetAvailableVolumes_ReturnsReadyDrivesWithVolumeSerialNumbers()
    {
        var provider = new WindowsDriveInfoProvider();

        IReadOnlyList<VolumeInfo> volumes = provider.GetAvailableVolumes();

        Assert.NotEmpty(volumes);
        foreach (VolumeInfo volume in volumes)
        {
            Assert.True(volume.IsReady);
            Assert.False(string.IsNullOrWhiteSpace(volume.DriveLetter));
            Assert.False(string.IsNullOrWhiteSpace(volume.RootPath));
            Assert.False(string.IsNullOrWhiteSpace(volume.FileSystem));
            Assert.True(volume.TotalSizeBytes > 0);
            Assert.True(volume.AvailableFreeSpaceBytes >= 0);
            Assert.Matches(VolumeSerialPattern, volume.VolumeSerialNumber);
            Assert.Equal(volume.VolumeSerialNumber, volume.VolumeId);
        }
    }

    [Fact]
    public void GetVolumeForPath_ResolvesVolumeForTempDirectory()
    {
        var provider = new WindowsDriveInfoProvider();
        string tempPath = Path.GetTempPath();
        string? expectedRoot = Path.GetPathRoot(tempPath);

        VolumeInfo? volume = provider.GetVolumeForPath(tempPath);

        Assert.NotNull(volume);
        Assert.Equal(expectedRoot, volume.RootPath, ignoreCase: true);
        Assert.Matches(VolumeSerialPattern, volume.VolumeSerialNumber);
    }
}
