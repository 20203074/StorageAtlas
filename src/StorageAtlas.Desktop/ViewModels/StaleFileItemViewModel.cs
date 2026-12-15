using StorageAtlas.Application.Models;
using StorageAtlas.Domain.Formatting;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Desktop.ViewModels;

public sealed class StaleFileItemViewModel : ObservableObject
{
    private readonly Action? _onSelectionChanged;
    private bool _isSelectedForDeletion;

    public StaleFileItemViewModel(StaleFileEntry entry, Action? onSelectionChanged = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _onSelectionChanged = onSelectionChanged;

        Name = entry.File.Name;
        FullPath = entry.File.FullPath;
        RelativeFolder = entry.RelativeFolder;
        ExtensionDisplay = string.IsNullOrEmpty(entry.File.Extension) ? "-" : entry.File.Extension;
        SizeBytes = entry.File.SizeBytes;
        SizeText = ByteSizeFormatter.Format(entry.File.SizeBytes);
        InactiveDays = entry.InactiveDays;
        InactiveDaysText = $"{entry.InactiveDays:N0}일";
        ReferenceTimestampDisplay = entry.ReferenceTimestampUtc == DateTime.MinValue
            ? "-"
            : entry.ReferenceTimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        IsProtected = entry.File.IsProtected;
    }

    public string Name { get; }
    public string FullPath { get; }
    public string RelativeFolder { get; }
    public string ExtensionDisplay { get; }
    public long SizeBytes { get; }
    public string SizeText { get; }
    public int InactiveDays { get; }
    public string InactiveDaysText { get; }
    public string ReferenceTimestampDisplay { get; }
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

public sealed record StaleAgePresetOption(string Label, int Days, bool IsCustom = false);

public sealed record StaleSizePresetOption(string Label, long MinimumBytes);

public sealed record StaleDateBasisOption(string Label, StaleFileDateBasis Basis);
