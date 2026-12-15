using System.Windows;
using Microsoft.Win32;
using StorageAtlas.Application.Services;
using StorageAtlas.Desktop.ViewModels;
using StorageAtlas.Desktop.Views;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Policies;
using StorageAtlas.Infrastructure.Catalog;
using StorageAtlas.Infrastructure.Deletion;
using StorageAtlas.Infrastructure.Drives;
using StorageAtlas.Infrastructure.Hashing;
using StorageAtlas.Infrastructure.Scanning;
using StorageAtlas.Infrastructure.Security;

namespace StorageAtlas.Desktop;

/// <summary>
/// Application composition root wiring Infrastructure implementations into Application services and WPF ViewModels.
/// </summary>
public partial class App : System.Windows.Application
{
    private MainViewModel? _mainViewModel;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        SqliteCatalogOptions catalogOptions = SqliteCatalogOptions.CreateDefault();
        IProtectedPathPolicy protectedPathPolicy = new ProtectedPathPolicy();
        IDriveInfoProvider driveInfoProvider = new WindowsDriveInfoProvider();
        IFileSystemScanner fileSystemScanner = new FileSystemScanner(protectedPathPolicy, driveInfoProvider);
        ICatalogRepository catalogRepository = new SqliteCatalogRepository(catalogOptions, protectedPathPolicy);
        IDeletionLogRepository deletionLogRepository = new SqliteDeletionLogRepository(catalogOptions);
        IFileHashProvider fileHashProvider = new Sha256FileHashProvider();
        IFileDeleter fileDeleter = new WindowsRecycleBinDeleter(protectedPathPolicy);
        IPrivilegeService privilegeService = new WindowsPrivilegeService();

        IStorageScanService scanService = new StorageScanService(driveInfoProvider, fileSystemScanner);
        IStorageAnalysisService analysisService = new StorageAnalysisService();
        IStorageCatalogService catalogService = new StorageCatalogService(catalogRepository, driveInfoProvider);
        IDuplicateDetectionService duplicateDetectionService = new DuplicateDetectionService(fileHashProvider);
        IStorageCleanupService cleanupService = new StorageCleanupService(
            fileDeleter,
            protectedPathPolicy,
            deletionLogRepository,
            driveInfoProvider);

        _mainViewModel = new MainViewModel(
            scanService,
            analysisService,
            PickFolderPath,
            catalogService,
            duplicateDetectionService,
            cleanupService,
            privilegeService,
            ShowDeleteConfirmationDialog,
            Shutdown);

        _mainViewModel.LoadDrives();
        _ = _mainViewModel.InitializeCatalogAsync();

        var mainWindow = new MainWindow
        {
            DataContext = _mainViewModel
        };

        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainViewModel?.CancelAllOperations();
        base.OnExit(e);
    }

    private static string? PickFolderPath()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "스캔할 폴더 선택",
            Multiselect = false
        };

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private bool ShowDeleteConfirmationDialog(DeleteConfirmationViewModel confirmationViewModel)
    {
        var dialog = new DeleteConfirmationDialog(confirmationViewModel)
        {
            Owner = MainWindow
        };

        return dialog.ShowDialog() == true;
    }
}
