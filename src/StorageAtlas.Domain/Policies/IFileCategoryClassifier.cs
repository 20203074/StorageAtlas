using StorageAtlas.Domain.Models;

namespace StorageAtlas.Domain.Policies;

public interface IFileCategoryClassifier
{
    /// <summary>
    /// Normalizes a file extension to lowercase with leading dot, or "(없음)" when missing.
    /// </summary>
    string NormalizeExtension(string? extension);

    /// <summary>
    /// Classifies a file extension into a logical FileCategory.
    /// </summary>
    FileCategory Classify(string? extension);
}
