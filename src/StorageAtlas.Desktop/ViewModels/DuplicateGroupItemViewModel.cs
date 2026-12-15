using System.Collections.ObjectModel;
using StorageAtlas.Domain.Formatting;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Desktop.ViewModels;

public sealed class DuplicateFileItemViewModel : ObservableObject
{
    private readonly Action? _onSelectionChanged;
    private bool _isSelectedForDeletion;

    public DuplicateFileItemViewModel(FileNode file, Action? onSelectionChanged = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        _onSelectionChanged = onSelectionChanged;

        Name = file.Name;
        FullPath = file.FullPath;
        SizeBytes = file.SizeBytes;
        SizeText = ByteSizeFormatter.Format(file.SizeBytes);
        LastModifiedDisplay = file.LastModifiedUtc == DateTime.MinValue
            ? "-"
            : file.LastModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        IsProtected = file.IsProtected;
    }

    public string Name { get; }
    public string FullPath { get; }
    public long SizeBytes { get; }
    public string SizeText { get; }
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

public sealed class DuplicateGroupItemViewModel : ObservableObject
{
    private readonly Action? _onSelectionChanged;

    public DuplicateGroupItemViewModel(DuplicateGroup group, Action? onSelectionChanged = null)
    {
        ArgumentNullException.ThrowIfNull(group);
        _onSelectionChanged = onSelectionChanged;

        Sha256Hash = group.Sha256Hash;
        ShortHash = group.Sha256Hash.Length > 12 ? group.Sha256Hash[..12] : group.Sha256Hash;
        FileSizeBytes = group.FileSizeBytes;
        FileSizeText = ByteSizeFormatter.Format(group.FileSizeBytes);
        Files = new ObservableCollection<DuplicateFileItemViewModel>(
            group.Files.Select(f => new DuplicateFileItemViewModel(f, HandleFileSelectionChanged)));
    }

    public string Sha256Hash { get; }
    public string ShortHash { get; }
    public long FileSizeBytes { get; }
    public string FileSizeText { get; }
    public ObservableCollection<DuplicateFileItemViewModel> Files { get; }

    public string RepresentativeName => Files.Count > 0 ? Files[0].Name : "-";
    public int FileCount => Files.Count;
    public long WastedBytes => Files.Count > 1 ? (Files.Count - 1L) * FileSizeBytes : 0L;
    public string WastedSizeText => ByteSizeFormatter.Format(WastedBytes);
    public int SelectedFileCount => Files.Count(static f => f.IsSelectedForDeletion);
    public bool AreAllFilesSelected => Files.Count > 0 && SelectedFileCount == Files.Count;

    public void SelectCopiesKeepingFirst()
    {
        for (int i = 0; i < Files.Count; i++)
        {
            Files[i].IsSelectedForDeletion = i > 0;
        }
    }

    public bool RemoveDeletedFiles(HashSet<string> deletedPaths)
    {
        bool removedAny = false;
        for (int i = Files.Count - 1; i >= 0; i--)
        {
            if (deletedPaths.Contains(Files[i].FullPath))
            {
                Files.RemoveAt(i);
                removedAny = true;
            }
        }

        if (removedAny)
        {
            OnPropertyChanged(nameof(RepresentativeName));
            OnPropertyChanged(nameof(FileCount));
            OnPropertyChanged(nameof(WastedBytes));
            OnPropertyChanged(nameof(WastedSizeText));
            OnPropertyChanged(nameof(SelectedFileCount));
            OnPropertyChanged(nameof(AreAllFilesSelected));
        }

        return removedAny;
    }

    private void HandleFileSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedFileCount));
        OnPropertyChanged(nameof(AreAllFilesSelected));
        _onSelectionChanged?.Invoke();
    }
}
