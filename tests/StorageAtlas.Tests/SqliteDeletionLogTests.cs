using System.IO;
using Microsoft.Data.Sqlite;
using StorageAtlas.Domain.Models;
using StorageAtlas.Infrastructure.Catalog;

namespace StorageAtlas.Tests;

public sealed class SqliteDeletionLogTests : IDisposable
{
    private readonly string _workspaceRoot;
    private readonly string _dbPath;

    public SqliteDeletionLogTests()
    {
        _workspaceRoot = Path.Combine(
            Path.GetTempPath(),
            $"StorageAtlas_DelLogTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspaceRoot);
        _dbPath = Path.Combine(_workspaceRoot, "catalog.db");
    }

    [Fact]
    public async Task AppendLogsAndGetRecentLogs_PersistsEntriesAndReturnsNewestFirst()
    {
        var repo = new SqliteDeletionLogRepository(
            new SqliteCatalogOptions { DatabasePath = _dbPath, UseConnectionPooling = false });

        DateTime t1 = new(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
        DateTime t2 = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        DateTime t3 = new(2026, 12, 12, 15, 30, 0, DateTimeKind.Utc);

        await repo.AppendLogsAsync(
        [
            new DeletionLogEntry(0, t1, @"D:\Old\a.zip", 1_024, "AAAA-1111", DeleteItemStatus.MovedToRecycleBin, "휴지통 이동 완료"),
            new DeletionLogEntry(0, t3, @"C:\Windows\system.ini", 512, "CCCC-3333", DeleteItemStatus.BlockedProtectedPath, "보호 경로 차단"),
            new DeletionLogEntry(0, t2, @"D:\Old\locked.dat", 4_096, "BBBB-2222", DeleteItemStatus.IoError, "파일 사용 중")
        ]);

        IReadOnlyList<DeletionLogEntry> logs = await repo.GetRecentLogsAsync();

        Assert.Equal(3, logs.Count);

        // Ordered newest-first (t3 -> t2 -> t1)
        Assert.Equal(@"C:\Windows\system.ini", logs[0].FullPath);
        Assert.Equal(DeleteItemStatus.BlockedProtectedPath, logs[0].Status);
        Assert.Equal("CCCC-3333", logs[0].VolumeSerialNumber);
        Assert.Equal(512L, logs[0].SizeBytes);
        Assert.Equal(t3, logs[0].DeletedAtUtc);
        Assert.True(logs[0].LogId > 0);

        Assert.Equal(@"D:\Old\locked.dat", logs[1].FullPath);
        Assert.Equal(DeleteItemStatus.IoError, logs[1].Status);
        Assert.Equal(t2, logs[1].DeletedAtUtc);

        Assert.Equal(@"D:\Old\a.zip", logs[2].FullPath);
        Assert.Equal(DeleteItemStatus.MovedToRecycleBin, logs[2].Status);
        Assert.Equal(t1, logs[2].DeletedAtUtc);

        // Respects maxCount limit
        IReadOnlyList<DeletionLogEntry> top2 = await repo.GetRecentLogsAsync(maxCount: 2);
        Assert.Equal(2, top2.Count);
        Assert.Equal(t3, top2[0].DeletedAtUtc);
        Assert.Equal(t2, top2[1].DeletedAtUtc);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_workspaceRoot))
            {
                Directory.Delete(_workspaceRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }
}
