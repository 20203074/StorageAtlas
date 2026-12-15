using StorageAtlas.Domain.Formatting;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Desktop.ViewModels;

public sealed class CatalogSearchResultItemViewModel
{
    public CatalogSearchResultItemViewModel(CatalogFileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        SnapshotId = entry.SnapshotId;
        Name = entry.Name;
        FullPath = entry.FullPath;
        ExtensionDisplay = string.IsNullOrEmpty(entry.Extension) ? "-" : entry.Extension;
        SizeBytes = entry.SizeBytes;
        SizeText = ByteSizeFormatter.Format(entry.SizeBytes);
        LastWriteDisplay = entry.LastWriteTimeUtc == DateTime.MinValue
            ? "-"
            : entry.LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        LastAccessDisplay = entry.LastAccessTimeUtc == DateTime.MinValue
            ? "-"
            : entry.LastAccessTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        IsProtected = entry.IsProtected;
    }

    public long SnapshotId { get; }
    public string Name { get; }
    public string FullPath { get; }
    public string ExtensionDisplay { get; }
    public long SizeBytes { get; }
    public string SizeText { get; }
    public string LastWriteDisplay { get; }
    public string LastAccessDisplay { get; }
    public bool IsProtected { get; }
}
