using System.Windows;
using StorageAtlas.Desktop.ViewModels;

namespace StorageAtlas.Desktop.Views;

public partial class ExtensionFilesWindow : Window
{
    private ExtensionFilesWindowViewModel _viewModel;

    public ExtensionFilesWindow(ExtensionFilesWindowViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;
        Closed += (_, _) => _viewModel.CancelPendingLoads();
    }

    public void UpdateViewModel(ExtensionFilesWindowViewModel newViewModel)
    {
        ArgumentNullException.ThrowIfNull(newViewModel);

        _viewModel.CancelPendingLoads();
        _viewModel = newViewModel;
        DataContext = _viewModel;
    }
}
