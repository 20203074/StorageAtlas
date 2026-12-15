using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Models;

public sealed record DeletePreview(
    IReadOnlyList<DeleteTarget> AllowedTargets,
    IReadOnlyList<DeleteTarget> BlockedProtectedTargets,
    long TotalReclaimableBytes)
{
    public bool HasProtectedTargets => BlockedProtectedTargets.Count > 0;
}
