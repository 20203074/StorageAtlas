namespace StorageAtlas.Domain.Policies;

/// <summary>
/// Pure domain safety policy identifying protected OS and volume paths.
/// </summary>
public sealed class ProtectedPathPolicy : IProtectedPathPolicy
{
    private static readonly string[] ProtectedSystemRoots =
    [
        @"C:\Windows",
        @"C:\Program Files",
        @"C:\Program Files (x86)"
    ];

    private static readonly string[] ProtectedSegmentNames =
    [
        "$Recycle.Bin",
        "System Volume Information"
    ];

    public bool IsProtected(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        string normalized = NormalizePath(path);
        if (normalized.Length == 0)
        {
            return true;
        }

        if (IsDriveRoot(normalized))
        {
            return true;
        }

        foreach (string protectedRoot in ProtectedSystemRoots)
        {
            if (IsPathEqualOrChildOf(normalized, protectedRoot))
            {
                return true;
            }
        }

        string[] segments = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            foreach (string protectedSegment in ProtectedSegmentNames)
            {
                if (segment.Equals(protectedSegment, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string NormalizePath(string path)
    {
        string trimmed = path.Trim().Replace('/', '\\');

        if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            trimmed = trimmed[4..];
        }

        // Resolve relative segments ("..", ".") lexically when path has a rooted drive prefix
        if (trimmed.Length >= 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
        {
            try
            {
                string canonicalTarget = trimmed.Length == 2 ? trimmed + @"\" : trimmed;
                trimmed = Path.GetFullPath(canonicalTarget);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Fall back to lexical trimmed string on malformed paths.
            }
        }

        if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
        {
            return trimmed + @"\";
        }

        if (trimmed.Length > 3)
        {
            trimmed = trimmed.TrimEnd('\\');
        }

        return trimmed;
    }

    private static bool IsDriveRoot(string normalizedPath)
    {
        return normalizedPath.Length == 3
            && char.IsLetter(normalizedPath[0])
            && normalizedPath[1] == ':'
            && normalizedPath[2] == '\\';
    }

    private static bool IsPathEqualOrChildOf(string candidate, string protectedRoot)
    {
        if (candidate.Equals(protectedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return candidate.Length > protectedRoot.Length
            && candidate.StartsWith(protectedRoot, StringComparison.OrdinalIgnoreCase)
            && candidate[protectedRoot.Length] == '\\';
    }
}
