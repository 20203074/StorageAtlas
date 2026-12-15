using StorageAtlas.Application.Models;
using StorageAtlas.Domain.Formatting;

namespace StorageAtlas.Desktop.ViewModels;

public sealed class LargeFileItemViewModel : ObservableObject
{
    private readonly Action? _onSelectionChanged;
    private bool _isSelectedForDeletion;

    public LargeFileItemViewModel(LargeFileEntry entry, Action? onSelectionChanged = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _onSelectionChanged = onSelectionChanged;

        Name = entry.File.Name;
        FullPath = entry.File.FullPath;
        RelativeFolder = entry.RelativeFolder;
        ExtensionDisplay = string.IsNullOrEmpty(entry.File.Extension) ? "-" : entry.File.Extension;
        SizeBytes = entry.File.SizeBytes;
        SizeText = ByteSizeFormatter.Format(entry.File.SizeBytes);
        PercentageOfFolder = entry.PercentageOfSelectedFolder;
        PercentageText = $"{entry.PercentageOfSelectedFolder:0.0}%";
        LastModifiedDisplay = entry.File.LastModifiedUtc == DateTime.MinValue
            ? "-"
            : entry.File.LastModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        IsProtected = entry.File.IsProtected;
    }

    public string Name { get; }
    public string FullPath { get; }
    public string RelativeFolder { get; }
    public string ExtensionDisplay { get; }
    public long SizeBytes { get; }
    public string SizeText { get; }
    public double PercentageOfFolder { get; }
    public string PercentageText { get; }
    public string LastModifiedDisplay { get; }
    public bool IsProtected { get; }

    public bool IsSelectedForDeletion
    {
        get => _isSelectedForDeletion;
        set
        {
            if (SetProperty(ref _isSelectedForDeletion, value))
            {
                _onSelectionChanged?.Invoke();
            }
        }
    }
}
