using System.ComponentModel;
using System.Diagnostics;
using StorageAtlas.Domain.Interfaces;

namespace StorageAtlas.Infrastructure.Shell;

/// <summary>
/// Opens files (highlighted) or folders in Windows Explorer safely without crashing on missing/offline paths.
/// </summary>
public sealed class WindowsExplorerService : IExplorerService
{
    public bool TryOpenInExplorer(string fullPath, bool isDirectory, out string? errorMessage)
    {
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(fullPath))
        {
            errorMessage = "열 대상 경로가 비어 있습니다.";
            return false;
        }

        string canonicalPath;
        try
        {
            canonicalPath = Path.GetFullPath(fullPath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errorMessage = $"올바르지 않은 경로입니다: {ex.Message}";
            return false;
        }

        bool exists = isDirectory ? Directory.Exists(canonicalPath) : File.Exists(canonicalPath);
        if (!exists)
        {
            errorMessage = $"경로가 존재하지 않거나 드라이브가 오프라인 상태입니다: {canonicalPath}";
            return false;
        }

        try
        {
            string arguments = isDirectory
                ? $"\"{canonicalPath}\""
                : $"/select,\"{canonicalPath}\"";

            var startInfo = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = arguments,
                UseShellExecute = true
            };

            Process.Start(startInfo);
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            errorMessage = $"Windows 탐색기를 실행할 수 없습니다: {ex.Message}";
            return false;
        }
    }
}
