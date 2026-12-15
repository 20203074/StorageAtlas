namespace StorageAtlas.Domain.Models;

public enum ScanSkipReason
{
    AccessDenied = 0,
    PathTooLong = 1,
    IoError = 2,
    ReparsePoint = 3,
    NotFound = 4,
    Other = 5
}

public sealed record ScanWarning(
    string Path,
    ScanSkipReason Reason,
    string Message,
    DateTime TimestampUtc);
