using StorageAtlas.Domain.Models;

namespace StorageAtlas.Domain.Policies;

/// <summary>
/// Pure domain policy mapping normalized file extensions to high-level storage categories.
/// </summary>
public sealed class DefaultFileCategoryClassifier : IFileCategoryClassifier
{
    public const string NoExtensionLabel = "(없음)";

    private static readonly Dictionary<string, FileCategory> ExtensionMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // Video
        [".mp4"] = FileCategory.Video,
        [".mkv"] = FileCategory.Video,
        [".avi"] = FileCategory.Video,
        [".mov"] = FileCategory.Video,
        [".wmv"] = FileCategory.Video,
        [".webm"] = FileCategory.Video,
        [".flv"] = FileCategory.Video,
        [".m4v"] = FileCategory.Video,
        [".mpg"] = FileCategory.Video,
        [".mpeg"] = FileCategory.Video,
        [".m2ts"] = FileCategory.Video,
        [".3gp"] = FileCategory.Video,
        [".vob"] = FileCategory.Video,

        // Image
        [".jpg"] = FileCategory.Image,
        [".jpeg"] = FileCategory.Image,
        [".png"] = FileCategory.Image,
        [".gif"] = FileCategory.Image,
        [".bmp"] = FileCategory.Image,
        [".webp"] = FileCategory.Image,
        [".heic"] = FileCategory.Image,
        [".heif"] = FileCategory.Image,
        [".raw"] = FileCategory.Image,
        [".cr2"] = FileCategory.Image,
        [".nef"] = FileCategory.Image,
        [".arw"] = FileCategory.Image,
        [".dng"] = FileCategory.Image,
        [".psd"] = FileCategory.Image,
        [".tif"] = FileCategory.Image,
        [".tiff"] = FileCategory.Image,
        [".svg"] = FileCategory.Image,
        [".ico"] = FileCategory.Image,
        [".avif"] = FileCategory.Image,

        // Audio
        [".mp3"] = FileCategory.Audio,
        [".wav"] = FileCategory.Audio,
        [".flac"] = FileCategory.Audio,
        [".aac"] = FileCategory.Audio,
        [".ogg"] = FileCategory.Audio,
        [".m4a"] = FileCategory.Audio,
        [".wma"] = FileCategory.Audio,
        [".opus"] = FileCategory.Audio,
        [".aiff"] = FileCategory.Audio,
        [".mid"] = FileCategory.Audio,
        [".midi"] = FileCategory.Audio,

        // Archive
        [".zip"] = FileCategory.Archive,
        [".7z"] = FileCategory.Archive,
        [".rar"] = FileCategory.Archive,
        [".tar"] = FileCategory.Archive,
        [".gz"] = FileCategory.Archive,
        [".tgz"] = FileCategory.Archive,
        [".bz2"] = FileCategory.Archive,
        [".xz"] = FileCategory.Archive,
        [".iso"] = FileCategory.Archive,
        [".cab"] = FileCategory.Archive,
        [".wim"] = FileCategory.Archive,
        [".img"] = FileCategory.Archive,
        [".dmg"] = FileCategory.Archive,
        [".zst"] = FileCategory.Archive,

        // Document
        [".pdf"] = FileCategory.Document,
        [".doc"] = FileCategory.Document,
        [".docx"] = FileCategory.Document,
        [".xls"] = FileCategory.Document,
        [".xlsx"] = FileCategory.Document,
        [".ppt"] = FileCategory.Document,
        [".pptx"] = FileCategory.Document,
        [".txt"] = FileCategory.Document,
        [".md"] = FileCategory.Document,
        [".hwp"] = FileCategory.Document,
        [".hwpx"] = FileCategory.Document,
        [".csv"] = FileCategory.Document,
        [".rtf"] = FileCategory.Document,
        [".odt"] = FileCategory.Document,
        [".ods"] = FileCategory.Document,
        [".odp"] = FileCategory.Document,
        [".epub"] = FileCategory.Document,
        [".log"] = FileCategory.Document,

        // Executable
        [".exe"] = FileCategory.Executable,
        [".msi"] = FileCategory.Executable,
        [".dll"] = FileCategory.Executable,
        [".bat"] = FileCategory.Executable,
        [".cmd"] = FileCategory.Executable,
        [".ps1"] = FileCategory.Executable,
        [".apk"] = FileCategory.Executable,
        [".com"] = FileCategory.Executable,
        [".sys"] = FileCategory.Executable,
        [".ocx"] = FileCategory.Executable,
        [".scr"] = FileCategory.Executable,
        [".appx"] = FileCategory.Executable,
        [".msix"] = FileCategory.Executable,
        [".jar"] = FileCategory.Executable,

        // Code
        [".cs"] = FileCategory.Code,
        [".py"] = FileCategory.Code,
        [".js"] = FileCategory.Code,
        [".jsx"] = FileCategory.Code,
        [".ts"] = FileCategory.Code,
        [".tsx"] = FileCategory.Code,
        [".html"] = FileCategory.Code,
        [".htm"] = FileCategory.Code,
        [".css"] = FileCategory.Code,
        [".scss"] = FileCategory.Code,
        [".less"] = FileCategory.Code,
        [".json"] = FileCategory.Code,
        [".xml"] = FileCategory.Code,
        [".xaml"] = FileCategory.Code,
        [".sql"] = FileCategory.Code,
        [".c"] = FileCategory.Code,
        [".cpp"] = FileCategory.Code,
        [".h"] = FileCategory.Code,
        [".hpp"] = FileCategory.Code,
        [".java"] = FileCategory.Code,
        [".go"] = FileCategory.Code,
        [".rs"] = FileCategory.Code,
        [".kt"] = FileCategory.Code,
        [".swift"] = FileCategory.Code,
        [".rb"] = FileCategory.Code,
        [".php"] = FileCategory.Code,
        [".sh"] = FileCategory.Code,
        [".yaml"] = FileCategory.Code,
        [".yml"] = FileCategory.Code,
        [".toml"] = FileCategory.Code,
        [".csproj"] = FileCategory.Code,
        [".sln"] = FileCategory.Code
    };

    public string NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return NoExtensionLabel;
        }

        string trimmed = extension.Trim();
        if (trimmed.Equals(NoExtensionLabel, StringComparison.Ordinal))
        {
            return NoExtensionLabel;
        }

        if (trimmed == ".")
        {
            return NoExtensionLabel;
        }

        return trimmed.StartsWith('.')
            ? trimmed.ToLowerInvariant()
            : "." + trimmed.ToLowerInvariant();
    }

    public FileCategory Classify(string? extension)
    {
        string normalized = NormalizeExtension(extension);
        if (normalized.Equals(NoExtensionLabel, StringComparison.Ordinal))
        {
            return FileCategory.Other;
        }

        return ExtensionMap.TryGetValue(normalized, out FileCategory category)
            ? category
            : FileCategory.Other;
    }
}
