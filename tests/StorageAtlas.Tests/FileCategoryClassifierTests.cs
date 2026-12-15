using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;

namespace StorageAtlas.Tests;

public sealed class FileCategoryClassifierTests
{
    private readonly DefaultFileCategoryClassifier _classifier = new();

    [Theory]
    [InlineData(".mp4", FileCategory.Video)]
    [InlineData(".MKV", FileCategory.Video)]
    [InlineData("Mov", FileCategory.Video)]
    [InlineData(".WEBM", FileCategory.Video)]
    [InlineData(".jpg", FileCategory.Image)]
    [InlineData(".JPEG", FileCategory.Image)]
    [InlineData(".Png", FileCategory.Image)]
    [InlineData(".HEIC", FileCategory.Image)]
    [InlineData(".psd", FileCategory.Image)]
    [InlineData(".mp3", FileCategory.Audio)]
    [InlineData(".FLAC", FileCategory.Audio)]
    [InlineData(".m4a", FileCategory.Audio)]
    [InlineData(".zip", FileCategory.Archive)]
    [InlineData(".7Z", FileCategory.Archive)]
    [InlineData(".iso", FileCategory.Archive)]
    [InlineData(".pdf", FileCategory.Document)]
    [InlineData(".DOCX", FileCategory.Document)]
    [InlineData(".hwp", FileCategory.Document)]
    [InlineData(".csv", FileCategory.Document)]
    [InlineData(".exe", FileCategory.Executable)]
    [InlineData(".MSI", FileCategory.Executable)]
    [InlineData(".ps1", FileCategory.Executable)]
    [InlineData(".apk", FileCategory.Executable)]
    [InlineData(".cs", FileCategory.Code)]
    [InlineData(".PY", FileCategory.Code)]
    [InlineData(".ts", FileCategory.Code)]
    [InlineData(".JSON", FileCategory.Code)]
    [InlineData(".sql", FileCategory.Code)]
    [InlineData(".unknownext", FileCategory.Other)]
    [InlineData("", FileCategory.Other)]
    [InlineData("   ", FileCategory.Other)]
    [InlineData(null, FileCategory.Other)]
    public void Classify_MapsExtensionsCaseInsensitivelyAndHandlesMissingExtension(
        string? extension,
        FileCategory expectedCategory)
    {
        Assert.Equal(expectedCategory, _classifier.Classify(extension));
    }

    [Theory]
    [InlineData(".MP4", ".mp4")]
    [InlineData("  .JpG ", ".jpg")]
    [InlineData("Cs", ".cs")]
    [InlineData("", "(없음)")]
    [InlineData("   ", "(없음)")]
    [InlineData(".", "(없음)")]
    [InlineData(null, "(없음)")]
    public void NormalizeExtension_LowercasesWithDotOrReturnsNoExtensionLabel(
        string? input,
        string expected)
    {
        Assert.Equal(expected, _classifier.NormalizeExtension(input));
    }
}
