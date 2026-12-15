namespace StorageAtlas.Domain.Interfaces;

public interface IPrivilegeService
{
    /// <summary>
    /// Returns true if the current process is running with elevated Windows Administrator privileges.
    /// </summary>
    bool IsAdministrator();

    /// <summary>
    /// Attempts to launch a new elevated instance of the application via UAC.
    /// Returns false without throwing if the user cancels the UAC prompt (Win32 error 1223).
    /// </summary>
    bool TryRestartAsAdministrator();
}
