using System.Runtime.InteropServices;
using System.Text;

namespace StorageAtlas.Infrastructure.Native;

internal static class Win32VolumeApi
{
    private const int MaxPathBuffer = 261;

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationNative(
        string rootPathName,
        StringBuilder volumeNameBuffer,
        int volumeNameSize,
        out uint volumeSerialNumber,
        out uint maximumComponentLength,
        out uint fileSystemFlags,
        StringBuilder fileSystemNameBuffer,
        int fileSystemNameSize);

    public static bool TryGetVolumeInformation(
        string rootPath,
        out string volumeLabel,
        out string fileSystemName,
        out string volumeSerialNumber)
    {
        volumeLabel = string.Empty;
        fileSystemName = string.Empty;
        volumeSerialNumber = string.Empty;

        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return false;
        }

        string normalizedRoot = rootPath.EndsWith('\\') ? rootPath : rootPath + "\\";
        var labelBuilder = new StringBuilder(MaxPathBuffer);
        var fileSystemBuilder = new StringBuilder(MaxPathBuffer);

        if (!GetVolumeInformationNative(
                normalizedRoot,
                labelBuilder,
                labelBuilder.Capacity,
                out uint serialNumber,
                out _,
                out _,
                fileSystemBuilder,
                fileSystemBuilder.Capacity))
        {
            return false;
        }

        volumeLabel = labelBuilder.ToString();
        fileSystemName = fileSystemBuilder.ToString();
        volumeSerialNumber = FormatSerialNumber(serialNumber);
        return true;
    }

    internal static string FormatSerialNumber(uint serialNumber)
    {
        ushort high = (ushort)(serialNumber >> 16);
        ushort low = (ushort)(serialNumber & 0xFFFF);
        return $"{high:X4}-{low:X4}";
    }
}
