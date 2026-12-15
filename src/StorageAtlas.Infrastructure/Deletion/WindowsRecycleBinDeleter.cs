using System.Runtime.InteropServices;
using System.Security;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;

namespace StorageAtlas.Infrastructure.Deletion;

/// <summary>
/// Moves files or directories safely to the Windows Recycle Bin via Win32 SHFileOperationW.
/// Never calls permanent deletion APIs and unconditionally blocks protected paths even when elevated.
/// </summary>
public sealed class WindowsRecycleBinDeleter : IFileDeleter
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    private const ushort RecycleBinFlags =
        FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT;

    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;
    private const int ShellErrorAccessDeniedSrc = 0x78;
    private const int ShellErrorSharingViolation = 0x7B;
    private const int ShellErrorSrcDoesNotExist = 0x402;

    private readonly IProtectedPathPolicy _protectedPathPolicy;

    public WindowsRecycleBinDeleter(IProtectedPathPolicy? protectedPathPolicy = null)
    {
        _protectedPathPolicy = protectedPathPolicy ?? new ProtectedPathPolicy();
    }

    public Task<DeleteItemResult> MoveToRecycleBinAsync(
        string fullPath,
        long knownSizeBytes = 0,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(
            () => MoveToRecycleBinInternal(fullPath, knownSizeBytes, cancellationToken),
            cancellationToken);
    }

    private DeleteItemResult MoveToRecycleBinInternal(
        string fullPath,
        long knownSizeBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return new DeleteItemResult(
                fullPath ?? string.Empty,
                Math.Max(0L, knownSizeBytes),
                DeleteItemStatus.Failed,
                "삭제 대상 경로가 비어 있습니다.");
        }

        string canonicalPath;
        try
        {
            canonicalPath = Path.GetFullPath(fullPath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new DeleteItemResult(
                fullPath,
                Math.Max(0L, knownSizeBytes),
                DeleteItemStatus.Failed,
                $"잘못된 경로입니다: {ex.Message}");
        }

        // Unconditional protection check (enforced even under Administrator privileges).
        if (_protectedPathPolicy.IsProtected(canonicalPath))
        {
            return new DeleteItemResult(
                canonicalPath,
                Math.Max(0L, knownSizeBytes),
                DeleteItemStatus.BlockedProtectedPath,
                "보호 경로 정책에 의해 삭제가 차단되었습니다.");
        }

        try
        {
            bool isFile = File.Exists(canonicalPath);
            bool isDirectory = !isFile && Directory.Exists(canonicalPath);

            if (!isFile && !isDirectory)
            {
                return new DeleteItemResult(
                    canonicalPath,
                    Math.Max(0L, knownSizeBytes),
                    DeleteItemStatus.NotFound,
                    "대상 파일 또는 폴더가 존재하지 않습니다.");
            }

            long sizeBytes = ResolveSizeBytes(canonicalPath, isFile, knownSizeBytes);

            cancellationToken.ThrowIfCancellationRequested();

            // pFrom must be double-null-terminated for SHFileOperationW.
            string doubleNullPath = canonicalPath + "\0\0";
            int resultCode;
            bool aborted;

            if (IntPtr.Size == 8)
            {
                var fileOp64 = new SHFILEOPSTRUCTW64
                {
                    hwnd = IntPtr.Zero,
                    wFunc = FO_DELETE,
                    pFrom = doubleNullPath,
                    pTo = null,
                    fFlags = RecycleBinFlags,
                    fAnyOperationsAborted = false,
                    hNameMappings = IntPtr.Zero,
                    lpszProgressTitle = null
                };

                resultCode = SHFileOperation64(ref fileOp64);
                aborted = fileOp64.fAnyOperationsAborted;
            }
            else
            {
                var fileOp32 = new SHFILEOPSTRUCTW32
                {
                    hwnd = IntPtr.Zero,
                    wFunc = FO_DELETE,
                    pFrom = doubleNullPath,
                    pTo = null,
                    fFlags = RecycleBinFlags,
                    fAnyOperationsAborted = false,
                    hNameMappings = IntPtr.Zero,
                    lpszProgressTitle = null
                };

                resultCode = SHFileOperation32(ref fileOp32);
                aborted = fileOp32.fAnyOperationsAborted;
            }

            if (resultCode == 0 && !aborted)
            {
                if (!File.Exists(canonicalPath) && !Directory.Exists(canonicalPath))
                {
                    return new DeleteItemResult(
                        canonicalPath,
                        sizeBytes,
                        DeleteItemStatus.MovedToRecycleBin,
                        "Windows 휴지통으로 이동되었습니다.");
                }

                return new DeleteItemResult(
                    canonicalPath,
                    sizeBytes,
                    DeleteItemStatus.Failed,
                    "휴지통 이동 호출 후에도 대상 경로가 남아 있습니다.");
            }

            if (aborted)
            {
                return new DeleteItemResult(
                    canonicalPath,
                    sizeBytes,
                    DeleteItemStatus.Failed,
                    "Windows Shell에 의해 휴지통 이동이 중단되었습니다.");
            }

            return MapShellError(canonicalPath, sizeBytes, resultCode);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return new DeleteItemResult(
                canonicalPath,
                Math.Max(0L, knownSizeBytes),
                DeleteItemStatus.AccessDenied,
                $"접근 권한이 부족합니다: {ex.Message}");
        }
        catch (IOException ex)
        {
            return new DeleteItemResult(
                canonicalPath,
                Math.Max(0L, knownSizeBytes),
                DeleteItemStatus.IoError,
                $"파일이 사용 중이거나 I/O 오류가 발생했습니다: {ex.Message}");
        }
        catch (Exception ex)
        {
            return new DeleteItemResult(
                canonicalPath,
                Math.Max(0L, knownSizeBytes),
                DeleteItemStatus.Failed,
                $"휴지통 이동 중 오류가 발생했습니다: {ex.Message}");
        }
    }

    private static long ResolveSizeBytes(string canonicalPath, bool isFile, long knownSizeBytes)
    {
        if (knownSizeBytes > 0)
        {
            return knownSizeBytes;
        }

        if (!isFile)
        {
            return 0L;
        }

        try
        {
            return new FileInfo(canonicalPath).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0L;
        }
    }

    private static DeleteItemResult MapShellError(string path, long sizeBytes, int code) => code switch
    {
        ErrorFileNotFound or ErrorPathNotFound or ShellErrorSrcDoesNotExist =>
            new DeleteItemResult(path, sizeBytes, DeleteItemStatus.NotFound, $"대상 경로를 찾을 수 없습니다 (코드: 0x{code:X})."),
        ErrorAccessDenied or ShellErrorAccessDeniedSrc =>
            new DeleteItemResult(path, sizeBytes, DeleteItemStatus.AccessDenied, $"접근이 거부되었습니다 (코드: 0x{code:X})."),
        ErrorSharingViolation or ErrorLockViolation or ShellErrorSharingViolation =>
            new DeleteItemResult(path, sizeBytes, DeleteItemStatus.IoError, $"다른 프로세스가 파일을 사용 중입니다 (코드: 0x{code:X})."),
        _ =>
            new DeleteItemResult(path, sizeBytes, DeleteItemStatus.Failed, $"Windows 휴지통 이동 실패 (SHFileOperationW 코드: 0x{code:X}).")
    };

    // On 64-bit Windows, SHFILEOPSTRUCTW uses default natural alignment (Pack = 0).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCTW64
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    // On 32-bit Windows, shellapi.h packs SHFILEOPSTRUCTW with 1-byte alignment (Pack = 1).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private struct SHFILEOPSTRUCTW32
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation64(ref SHFILEOPSTRUCTW64 fileOp);

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation32(ref SHFILEOPSTRUCTW32 fileOp);
}
