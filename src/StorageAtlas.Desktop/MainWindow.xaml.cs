using System.Windows;
using System.Windows.Input;
using StorageAtlas.Desktop.ViewModels;

namespace StorageAtlas.Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void FolderTreeView_OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.SelectedFolder = e.NewValue as FolderTreeItemViewModel;
        }
    }

    private void ExtensionStatsGrid_OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel viewModel && viewModel.SelectedExtensionStat is not null)
        {
            viewModel.OpenExtensionFilesWindow(viewModel.SelectedExtensionStat);
            e.Handled = true;
        }
    }
}
