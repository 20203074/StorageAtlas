using System.Windows;
using StorageAtlas.Desktop.ViewModels;

namespace StorageAtlas.Desktop.Views;

public partial class DeleteConfirmationDialog : Window
{
    public DeleteConfirmationDialog(DeleteConfirmationViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
    }

    private void ConfirmButton_OnClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
