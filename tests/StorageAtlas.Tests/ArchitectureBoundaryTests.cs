using System.Reflection;
using StorageAtlas.Application.Services;
using StorageAtlas.Desktop.ViewModels;
using StorageAtlas.Domain.Models;
using StorageAtlas.Infrastructure.Scanning;

namespace StorageAtlas.Tests;

public sealed class ArchitectureBoundaryTests
{
    [Fact]
    public void DomainAssembly_HasNoUiOrExternalPackageDependencies()
    {
        Assembly domainAssembly = typeof(FileNode).Assembly;
        AssemblyName[] references = domainAssembly.GetReferencedAssemblies();

        Assert.DoesNotContain(references, r => IsUiAssembly(r.Name));
        Assert.All(
            references,
            r => Assert.True(
                r.Name is not null &&
                (r.Name.Equals("System.Runtime", StringComparison.OrdinalIgnoreCase) ||
                 r.Name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)),
                $"StorageAtlas.Domain must not reference external assembly '{r.Name}'."));
    }

    [Fact]
    public void InfrastructureAssembly_DoesNotReferenceUiOrDesktopAssemblies()
    {
        Assembly infraAssembly = typeof(FileSystemScanner).Assembly;
        AssemblyName[] references = infraAssembly.GetReferencedAssemblies();

        Assert.DoesNotContain(references, r => IsUiAssembly(r.Name));
        Assert.DoesNotContain(
            references,
            r => string.Equals(r.Name, "StorageAtlas.Desktop", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ApplicationAssembly_DoesNotReferenceInfrastructureOrUiAssemblies()
    {
        Assembly appAssembly = typeof(StorageScanService).Assembly;
        AssemblyName[] references = appAssembly.GetReferencedAssemblies();

        Assert.DoesNotContain(references, r => IsUiAssembly(r.Name));
        Assert.DoesNotContain(
            references,
            r => string.Equals(r.Name, "StorageAtlas.Infrastructure", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            references,
            r => string.Equals(r.Name, "StorageAtlas.Desktop", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MainViewModel_LoadsDrivesAndPopulatesTreeAndLargeFilesWithoutDirectFileIo()
    {
        var mockVolume = new VolumeInfo
        {
            RootPath = @"Z:\",
            DriveLetter = "Z:",
            VolumeLabel = "MockExternal",
            VolumeSerialNumber = "ABCD-1234",
            FileSystem = "NTFS",
            DriveType = VolumeDriveType.Removable,
            TotalSizeBytes = 100_000,
            AvailableFreeSpaceBytes = 40_000,
            IsReady = true
        };

        var bigFile = new FileNode("movie.mkv", @"Z:\Media\movie.mkv", false, 20_000, 20_000, 1, 0, DateTime.UtcNow, ".mkv", false);
        var mediaDir = new FileNode("Media", @"Z:\Media", true, 20_000, 20_000, 1, 0, DateTime.UtcNow, null, false, [bigFile]);
        var rootNode = new FileNode(@"Z:\", @"Z:\", true, 20_000, 0, 1, 1, DateTime.UtcNow, null, true, [mediaDir]);

        var mockResult = new ScanResult(
            rootNode: rootNode,
            targetPath: @"Z:\",
            volume: mockVolume,
            totalFiles: 1,
            totalDirectories: 1,
            totalBytes: 20_000,
            skippedErrorCount: 0,
            skippedReparsePointCount: 0,
            warnings: Array.Empty<ScanWarning>(),
            startedAtUtc: DateTime.UtcNow.AddSeconds(-1),
            completedAtUtc: DateTime.UtcNow);

        var viewModel = new MainViewModel(
            new FakeScanService(mockVolume, mockResult),
            new StorageAnalysisService());

        viewModel.LoadDrives();

        Assert.Single(viewModel.Drives);
        Assert.Equal("ABCD-1234", viewModel.SelectedDrive?.SerialNumberDisplay);

        await viewModel.StartScanAsync();

        Assert.Single(viewModel.RootFolders);
        Assert.Single(viewModel.RootFolders[0].Children);
        Assert.Equal("Media", viewModel.RootFolders[0].Children[0].Name);
        Assert.Single(viewModel.LargeFiles);
        Assert.Equal("movie.mkv", viewModel.LargeFiles[0].Name);
    }

    private static bool IsUiAssembly(string? assemblyName)
    {
        if (string.IsNullOrEmpty(assemblyName))
        {
            return false;
        }

        return assemblyName.StartsWith("System.Windows", StringComparison.OrdinalIgnoreCase)
            || assemblyName.StartsWith("PresentationFramework", StringComparison.OrdinalIgnoreCase)
            || assemblyName.StartsWith("PresentationCore", StringComparison.OrdinalIgnoreCase)
            || assemblyName.StartsWith("WindowsBase", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakeScanService(VolumeInfo volume, ScanResult result) : IStorageScanService
    {
        public IReadOnlyList<VolumeInfo> GetConnectedVolumes() => [volume];

        public Task<ScanResult> ScanVolumeAsync(
            VolumeInfo targetVolume,
            IProgress<ScanProgress>? progress = null,
            ScanOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(result);

        public Task<ScanResult> ScanPathAsync(
            string targetPath,
            IProgress<ScanProgress>? progress = null,
            ScanOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }
}
