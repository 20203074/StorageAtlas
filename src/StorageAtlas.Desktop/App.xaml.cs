using System.Windows;
using Microsoft.Win32;
using StorageAtlas.Application.Services;
using StorageAtlas.Desktop.ViewModels;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Policies;
using StorageAtlas.Infrastructure.Drives;
using StorageAtlas.Infrastructure.Scanning;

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

        IProtectedPathPolicy protectedPathPolicy = new ProtectedPathPolicy();
        IDriveInfoProvider driveInfoProvider = new WindowsDriveInfoProvider();
        IFileSystemScanner fileSystemScanner = new FileSystemScanner(protectedPathPolicy, driveInfoProvider);

        IStorageScanService scanService = new StorageScanService(driveInfoProvider, fileSystemScanner);
        IStorageAnalysisService analysisService = new StorageAnalysisService();

        _mainViewModel = new MainViewModel(scanService, analysisService, PickFolderPath);
        _mainViewModel.LoadDrives();

        var mainWindow = new MainWindow
        {
            DataContext = _mainViewModel
        };

        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainViewModel?.CancelScan();
        base.OnExit(e);
    }

    private static string? PickFolderPath()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "스캔할 폴더 선택 (읽기 전용)",
            Multiselect = false
        };

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
