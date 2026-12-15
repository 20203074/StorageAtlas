using StorageAtlas.Domain.Models;

namespace StorageAtlas.Desktop.ViewModels;

public sealed class ScanWarningItemViewModel
{
    public ScanWarningItemViewModel(ScanWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);

        Reason = warning.Reason;
        ReasonDisplay = warning.Reason switch
        {
            ScanSkipReason.AccessDenied => "접근 거부",
            ScanSkipReason.ReparsePoint => "심볼릭 링크/정션",
            ScanSkipReason.PathTooLong => "경로 길이 초과",
            ScanSkipReason.IoError => "I/O 오류",
            ScanSkipReason.NotFound => "항목 없음",
            _ => "기타 오류"
        };
        Path = warning.Path;
        Message = warning.Message;
        TimestampDisplay = warning.TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
    }

    public ScanSkipReason Reason { get; }
    public string ReasonDisplay { get; }
    public string Path { get; }
    public string Message { get; }
    public string TimestampDisplay { get; }
}
