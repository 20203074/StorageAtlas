using StorageAtlas.Application.Models;
using StorageAtlas.Domain.Formatting;

namespace StorageAtlas.Desktop.ViewModels;

public sealed record DeleteConfirmationItemViewModel(string FullPath, string SizeText);

public sealed class DeleteConfirmationViewModel
{
    public DeleteConfirmationViewModel(DeletePreview preview, string? extraWarningMessage = null)
    {
        ArgumentNullException.ThrowIfNull(preview);

        Preview = preview;
        AllowedItems = preview.AllowedTargets
            .Select(static t => new DeleteConfirmationItemViewModel(t.FullPath, ByteSizeFormatter.Format(t.SizeBytes)))
            .ToList();
        BlockedProtectedItems = preview.BlockedProtectedTargets
            .Select(static t => new DeleteConfirmationItemViewModel(t.FullPath, ByteSizeFormatter.Format(t.SizeBytes)))
            .ToList();

        AllowedCount = AllowedItems.Count;
        BlockedProtectedCount = BlockedProtectedItems.Count;
        TotalReclaimableText = ByteSizeFormatter.Format(preview.TotalReclaimableBytes);
        HasProtectedExclusions = BlockedProtectedCount > 0;
        ProtectedExclusionNotice = HasProtectedExclusions
            ? $"보호 경로 {BlockedProtectedCount:N0}개는 시스템 안전 정책에 따라 자동 제외되었습니다. (관리자 권한에서도 삭제 차단)"
            : string.Empty;

        ExtraWarningMessage = extraWarningMessage ?? string.Empty;
        HasExtraWarning = !string.IsNullOrWhiteSpace(extraWarningMessage);
        CanConfirm = AllowedCount > 0;
    }

    public DeletePreview Preview { get; }
    public IReadOnlyList<DeleteConfirmationItemViewModel> AllowedItems { get; }
    public IReadOnlyList<DeleteConfirmationItemViewModel> BlockedProtectedItems { get; }
    public int AllowedCount { get; }
    public int BlockedProtectedCount { get; }
    public string TotalReclaimableText { get; }
    public bool HasProtectedExclusions { get; }
    public string ProtectedExclusionNotice { get; }
    public bool HasExtraWarning { get; }
    public string ExtraWarningMessage { get; }
    public bool CanConfirm { get; }
}
