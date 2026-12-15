namespace StorageAtlas.Domain.Policies;

public interface IProtectedPathPolicy
{
    /// <summary>
    /// Returns true if the path is protected by system safety rules and must never be modified or deleted.
    /// </summary>
    bool IsProtected(string path);
}
