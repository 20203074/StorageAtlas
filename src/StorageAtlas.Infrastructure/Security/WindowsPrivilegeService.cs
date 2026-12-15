using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using StorageAtlas.Domain.Interfaces;

namespace StorageAtlas.Infrastructure.Security;

/// <summary>
/// Checks Windows elevation state and supports optional UAC restart with graceful cancel handling.
/// </summary>
public sealed class WindowsPrivilegeService : IPrivilegeService
{
    private const int ErrorCancelledByUser = 1223;

    public bool IsAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public bool TryRestartAsAdministrator()
    {
        string? executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Environment.CurrentDirectory
            };

            using Process? started = Process.Start(startInfo);
            return started is not null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelledByUser)
        {
            // User clicked "No" on UAC prompt: remain running normally without crashing.
            return false;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
