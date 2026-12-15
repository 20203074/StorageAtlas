using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;

namespace StorageAtlas.Infrastructure.Catalog;

/// <summary>
/// Offline SQLite catalog repository using WAL journaling and transactional batched inserts.
/// </summary>
public sealed class SqliteCatalogRepository : ICatalogRepository
{
    private const int CancellationCheckInterval = 256;
    private readonly SqliteCatalogOptions _options;
    private readonly IProtectedPathPolicy _protectedPathPolicy;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public SqliteCatalogRepository(
        SqliteCatalogOptions? options = null,
        IProtectedPathPolicy? protectedPathPolicy = null)
    {
        _options = options ?? SqliteCatalogOptions.CreateDefault();
        _protectedPathPolicy = protectedPathPolicy ?? new ProtectedPathPolicy();

        if (string.IsNullOrWhiteSpace(_options.DatabasePath))
        {
            throw new ArgumentException("Catalog database path must not be empty.", nameof(options));
        }
    }

    public string DatabasePath => _options.DatabasePath;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            string? directory = Path.GetDirectoryName(Path.GetFullPath(_options.DatabasePath));
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                PRAGMA foreign_keys = ON;

                CREATE TABLE IF NOT EXISTS Volumes (
                    VolumeSerialNumber TEXT PRIMARY KEY NOT NULL,
                    LastDriveLetter    TEXT NOT NULL,
                    VolumeLabel        TEXT NOT NULL,
                    FileSystem         TEXT NOT NULL,
                    TotalSizeBytes     INTEGER NOT NULL,
                    LastScannedAtUtc   TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Snapshots (
                    SnapshotId         INTEGER PRIMARY KEY AUTOINCREMENT,
                    VolumeSerialNumber TEXT NOT NULL,
                    RootPath           TEXT NOT NULL,
                    ScannedAtUtc       TEXT NOT NULL,
                    TotalSizeBytes     INTEGER NOT NULL,
                    FileCount          INTEGER NOT NULL,
                    DirectoryCount     INTEGER NOT NULL,
                    WarningCount       INTEGER NOT NULL,
                    FOREIGN KEY (VolumeSerialNumber) REFERENCES Volumes(VolumeSerialNumber) ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS FileEntries (
                    EntryId           INTEGER PRIMARY KEY AUTOINCREMENT,
                    SnapshotId        INTEGER NOT NULL,
                    FullPath          TEXT NOT NULL,
                    Name              TEXT NOT NULL,
                    Extension         TEXT NULL,
                    IsDirectory       INTEGER NOT NULL,
                    SizeBytes         INTEGER NOT NULL,
                    LastWriteTimeUtc  TEXT NOT NULL,
                    LastAccessTimeUtc TEXT NOT NULL,
                    FOREIGN KEY (SnapshotId) REFERENCES Snapshots(SnapshotId) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS IX_Snapshots_Volume_ScannedAt
                    ON Snapshots (VolumeSerialNumber, ScannedAtUtc DESC);

                CREATE INDEX IF NOT EXISTS IX_FileEntries_Snapshot_Extension_Size
                    ON FileEntries (SnapshotId, Extension COLLATE NOCASE, SizeBytes DESC);

                CREATE INDEX IF NOT EXISTS IX_FileEntries_Snapshot_Name
                    ON FileEntries (SnapshotId, Name COLLATE NOCASE);

                CREATE INDEX IF NOT EXISTS IX_FileEntries_Snapshot_IsDir_Size
                    ON FileEntries (SnapshotId, IsDirectory, SizeBytes DESC);

                CREATE TABLE IF NOT EXISTS DeletionLogs (
                    LogId              INTEGER PRIMARY KEY AUTOINCREMENT,
                    DeletedAtUtc       TEXT NOT NULL,
                    FullPath           TEXT NOT NULL,
                    SizeBytes          INTEGER NOT NULL,
                    VolumeSerialNumber TEXT NOT NULL,
                    Status             TEXT NOT NULL,
                    Reason             TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_DeletionLogs_DeletedAt
                    ON DeletionLogs (DeletedAtUtc DESC, LogId DESC);

                CREATE TABLE IF NOT EXISTS FileHashCache (
                    FullPath              TEXT PRIMARY KEY NOT NULL COLLATE NOCASE,
                    SizeBytes             INTEGER NOT NULL,
                    LastWriteTimeUtcTicks INTEGER NOT NULL,
                    PartialSha256         TEXT NULL,
                    FullSha256            TEXT NULL,
                    UpdatedAtUtc          TEXT NOT NULL
                );
                """;

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<SnapshotSummary> SaveScanResultAsync(
        ScanResult scanResult,
        IProgress<CatalogSaveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scanResult);
        cancellationToken.ThrowIfCancellationRequested();

        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        return await Task.Run(
            () => SaveScanResultInternalAsync(scanResult, progress, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CatalogVolumeSummary>> GetVolumesAsync(
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                v.VolumeSerialNumber,
                v.LastDriveLetter,
                v.VolumeLabel,
                v.FileSystem,
                v.TotalSizeBytes,
                v.LastScannedAtUtc,
                COUNT(s.SnapshotId) AS SnapshotCount
            FROM Volumes v
            LEFT JOIN Snapshots s ON s.VolumeSerialNumber = v.VolumeSerialNumber
            GROUP BY
                v.VolumeSerialNumber,
                v.LastDriveLetter,
                v.VolumeLabel,
                v.FileSystem,
                v.TotalSizeBytes,
                v.LastScannedAtUtc
            ORDER BY v.LastScannedAtUtc DESC, v.LastDriveLetter ASC;
            """;

        var volumes = new List<CatalogVolumeSummary>();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            volumes.Add(new CatalogVolumeSummary(
                VolumeSerialNumber: reader.GetString(0),
                LastDriveLetter: reader.GetString(1),
                VolumeLabel: reader.GetString(2),
                FileSystem: reader.GetString(3),
                TotalSizeBytes: reader.GetInt64(4),
                LastScannedAtUtc: ParseUtcTimestamp(reader.GetString(5)),
                SnapshotCount: reader.GetInt32(6)));
        }

        return volumes;
    }

    public async Task<IReadOnlyList<SnapshotSummary>> GetSnapshotsAsync(
        string? volumeSerialNumber = null,
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();

        if (string.IsNullOrWhiteSpace(volumeSerialNumber))
        {
            command.CommandText = """
                SELECT
                    s.SnapshotId,
                    s.VolumeSerialNumber,
                    s.RootPath,
                    s.ScannedAtUtc,
                    s.TotalSizeBytes,
                    s.FileCount,
                    s.DirectoryCount,
                    s.WarningCount,
                    v.VolumeLabel,
                    v.LastDriveLetter,
                    v.FileSystem
                FROM Snapshots s
                INNER JOIN Volumes v ON v.VolumeSerialNumber = s.VolumeSerialNumber
                ORDER BY s.ScannedAtUtc DESC, s.SnapshotId DESC;
                """;
        }
        else
        {
            command.CommandText = """
                SELECT
                    s.SnapshotId,
                    s.VolumeSerialNumber,
                    s.RootPath,
                    s.ScannedAtUtc,
                    s.TotalSizeBytes,
                    s.FileCount,
                    s.DirectoryCount,
                    s.WarningCount,
                    v.VolumeLabel,
                    v.LastDriveLetter,
                    v.FileSystem
                FROM Snapshots s
                INNER JOIN Volumes v ON v.VolumeSerialNumber = s.VolumeSerialNumber
                WHERE s.VolumeSerialNumber = $volumeSerialNumber
                ORDER BY s.ScannedAtUtc DESC, s.SnapshotId DESC;
                """;
            command.Parameters.AddWithValue("$volumeSerialNumber", volumeSerialNumber.Trim());
        }

        var snapshots = new List<SnapshotSummary>();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            snapshots.Add(new SnapshotSummary(
                SnapshotId: reader.GetInt64(0),
                VolumeSerialNumber: reader.GetString(1),
                RootPath: reader.GetString(2),
                ScannedAtUtc: ParseUtcTimestamp(reader.GetString(3)),
                TotalSizeBytes: reader.GetInt64(4),
                FileCount: reader.GetInt64(5),
                DirectoryCount: reader.GetInt64(6),
                WarningCount: reader.GetInt32(7),
                VolumeLabel: reader.GetString(8),
                LastDriveLetter: reader.GetString(9),
                FileSystem: reader.GetString(10)));
        }

        return snapshots;
    }

    public async Task<ScanResult?> LoadSnapshotTreeAsync(
        long snapshotId,
        IProgress<CatalogSaveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        return await Task.Run(
            () => LoadSnapshotTreeInternalAsync(snapshotId, progress, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CatalogFileEntry>> SearchEntriesAsync(
        CatalogSearchQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        int maxResults = Math.Clamp(query.MaxResults, 1, 5_000);

        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();

        var sql = new StringBuilder("""
            SELECT
                EntryId,
                SnapshotId,
                FullPath,
                Name,
                Extension,
                IsDirectory,
                SizeBytes,
                LastWriteTimeUtc,
                LastAccessTimeUtc
            FROM FileEntries
            WHERE 1 = 1
            """);

        if (query.SnapshotId.HasValue)
        {
            sql.Append(" AND SnapshotId = $snapshotId");
            command.Parameters.AddWithValue("$snapshotId", query.SnapshotId.Value);
        }

        if (!query.IncludeDirectories)
        {
            sql.Append(" AND IsDirectory = 0");
        }

        if (!string.IsNullOrWhiteSpace(query.NameContains))
        {
            string escaped = EscapeLikePattern(query.NameContains.Trim());
            sql.Append(" AND Name LIKE $namePattern ESCAPE '\\' COLLATE NOCASE");
            command.Parameters.AddWithValue("$namePattern", $"%{escaped}%");
        }

        if (!string.IsNullOrWhiteSpace(query.Extension))
        {
            string normalizedExt = NormalizeExtensionFilter(query.Extension);
            sql.Append(" AND Extension = $extension COLLATE NOCASE");
            command.Parameters.AddWithValue("$extension", normalizedExt);
        }

        sql.Append(" ORDER BY SizeBytes DESC, Name ASC LIMIT $limit;");
        command.Parameters.AddWithValue("$limit", maxResults);
        command.CommandText = sql.ToString();

        var results = new List<CatalogFileEntry>();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string fullPath = reader.GetString(2);
            results.Add(new CatalogFileEntry(
                EntryId: reader.GetInt64(0),
                SnapshotId: reader.GetInt64(1),
                FullPath: fullPath,
                Name: reader.GetString(3),
                Extension: reader.IsDBNull(4) ? null : reader.GetString(4),
                IsDirectory: reader.GetInt32(5) != 0,
                SizeBytes: reader.GetInt64(6),
                LastWriteTimeUtc: ParseUtcTimestamp(reader.GetString(7)),
                LastAccessTimeUtc: ParseUtcTimestamp(reader.GetString(8)),
                IsProtected: _protectedPathPolicy.IsProtected(fullPath)));
        }

        return results;
    }

    private async Task<SnapshotSummary> SaveScanResultInternalAsync(
        ScanResult scanResult,
        IProgress<CatalogSaveProgress>? progress,
        CancellationToken cancellationToken)
    {
        long totalExpectedEntries = 1L + scanResult.TotalDirectories + scanResult.TotalFiles;
        progress?.Report(new CatalogSaveProgress(0, totalExpectedEntries, "SQLite 카탈로그 저장 준비 중..."));

        VolumeInfo effectiveVolume = ResolveEffectiveVolume(scanResult);
        string scannedAtIso = FormatUtcTimestamp(scanResult.CompletedAtUtc);

        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        // 1. Upsert Volume metadata (keyed by VolumeSerialNumber)
        await using (SqliteCommand volumeCmd = connection.CreateCommand())
        {
            volumeCmd.Transaction = transaction;
            volumeCmd.CommandText = """
                INSERT INTO Volumes (
                    VolumeSerialNumber,
                    LastDriveLetter,
                    VolumeLabel,
                    FileSystem,
                    TotalSizeBytes,
                    LastScannedAtUtc
                )
                VALUES (
                    $serial,
                    $driveLetter,
                    $label,
                    $fileSystem,
                    $totalSize,
                    $lastScannedAt
                )
                ON CONFLICT(VolumeSerialNumber) DO UPDATE SET
                    LastDriveLetter  = excluded.LastDriveLetter,
                    VolumeLabel      = excluded.VolumeLabel,
                    FileSystem       = excluded.FileSystem,
                    TotalSizeBytes   = excluded.TotalSizeBytes,
                    LastScannedAtUtc = excluded.LastScannedAtUtc;
                """;
            volumeCmd.Parameters.AddWithValue("$serial", effectiveVolume.VolumeSerialNumber);
            volumeCmd.Parameters.AddWithValue("$driveLetter", effectiveVolume.DriveLetter);
            volumeCmd.Parameters.AddWithValue("$label", effectiveVolume.VolumeLabel);
            volumeCmd.Parameters.AddWithValue("$fileSystem", effectiveVolume.FileSystem);
            volumeCmd.Parameters.AddWithValue("$totalSize", effectiveVolume.TotalSizeBytes);
            volumeCmd.Parameters.AddWithValue("$lastScannedAt", scannedAtIso);
            await volumeCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // 2. Insert Snapshot row
        long snapshotId;
        await using (SqliteCommand snapshotCmd = connection.CreateCommand())
        {
            snapshotCmd.Transaction = transaction;
            snapshotCmd.CommandText = """
                INSERT INTO Snapshots (
                    VolumeSerialNumber,
                    RootPath,
                    ScannedAtUtc,
                    TotalSizeBytes,
                    FileCount,
                    DirectoryCount,
                    WarningCount
                )
                VALUES (
                    $serial,
                    $rootPath,
                    $scannedAt,
                    $totalSize,
                    $fileCount,
                    $dirCount,
                    $warningCount
                );
                SELECT last_insert_rowid();
                """;
            snapshotCmd.Parameters.AddWithValue("$serial", effectiveVolume.VolumeSerialNumber);
            snapshotCmd.Parameters.AddWithValue("$rootPath", scanResult.TargetPath);
            snapshotCmd.Parameters.AddWithValue("$scannedAt", scannedAtIso);
            snapshotCmd.Parameters.AddWithValue("$totalSize", scanResult.TotalBytes);
            snapshotCmd.Parameters.AddWithValue("$fileCount", scanResult.TotalFiles);
            snapshotCmd.Parameters.AddWithValue("$dirCount", scanResult.TotalDirectories);
            snapshotCmd.Parameters.AddWithValue("$warningCount", scanResult.Warnings.Count);

            object? scalar = await snapshotCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            snapshotId = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
        }

        // 3. Batched transactional insert of FileEntries using one prepared statement
        await using (SqliteCommand insertCmd = connection.CreateCommand())
        {
            insertCmd.Transaction = transaction;
            insertCmd.CommandText = """
                INSERT INTO FileEntries (
                    SnapshotId,
                    FullPath,
                    Name,
                    Extension,
                    IsDirectory,
                    SizeBytes,
                    LastWriteTimeUtc,
                    LastAccessTimeUtc
                )
                VALUES (
                    $snapshotId,
                    $fullPath,
                    $name,
                    $extension,
                    $isDirectory,
                    $sizeBytes,
                    $lastWriteUtc,
                    $lastAccessUtc
                );
                """;

            SqliteParameter pSnapshotId = insertCmd.Parameters.Add("$snapshotId", SqliteType.Integer);
            SqliteParameter pFullPath = insertCmd.Parameters.Add("$fullPath", SqliteType.Text);
            SqliteParameter pName = insertCmd.Parameters.Add("$name", SqliteType.Text);
            SqliteParameter pExtension = insertCmd.Parameters.Add("$extension", SqliteType.Text);
            SqliteParameter pIsDirectory = insertCmd.Parameters.Add("$isDirectory", SqliteType.Integer);
            SqliteParameter pSizeBytes = insertCmd.Parameters.Add("$sizeBytes", SqliteType.Integer);
            SqliteParameter pLastWrite = insertCmd.Parameters.Add("$lastWriteUtc", SqliteType.Text);
            SqliteParameter pLastAccess = insertCmd.Parameters.Add("$lastAccessUtc", SqliteType.Text);

            pSnapshotId.Value = snapshotId;
            insertCmd.Prepare();

            var stack = new Stack<FileNode>();
            stack.Push(scanResult.RootNode);

            long insertedCount = 0;
            var stopwatch = Stopwatch.StartNew();
            long lastReportMs = 0;

            while (stack.Count > 0)
            {
                if ((insertedCount % CancellationCheckInterval) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                FileNode node = stack.Pop();

                pFullPath.Value = node.FullPath;
                pName.Value = node.Name;
                pExtension.Value = node.Extension is null ? DBNull.Value : node.Extension;
                pIsDirectory.Value = node.IsDirectory ? 1 : 0;
                pSizeBytes.Value = node.SizeBytes;
                pLastWrite.Value = FormatUtcTimestamp(node.LastModifiedUtc);
                pLastAccess.Value = FormatUtcTimestamp(node.LastAccessedUtc);

                insertCmd.ExecuteNonQuery();
                insertedCount++;

                if (node.IsDirectory)
                {
                    for (int i = node.Children.Count - 1; i >= 0; i--)
                    {
                        stack.Push(node.Children[i]);
                    }
                }

                if (progress is not null && (stopwatch.ElapsedMilliseconds - lastReportMs) >= 100)
                {
                    lastReportMs = stopwatch.ElapsedMilliseconds;
                    progress.Report(new CatalogSaveProgress(
                        insertedCount,
                        totalExpectedEntries,
                        $"파일 항목 저장 중... ({insertedCount:N0} / {totalExpectedEntries:N0})"));
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new CatalogSaveProgress(totalExpectedEntries, totalExpectedEntries, "트랜잭션 커밋 중..."));
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        progress?.Report(new CatalogSaveProgress(totalExpectedEntries, totalExpectedEntries, "스냅샷 저장 완료"));

        return new SnapshotSummary(
            SnapshotId: snapshotId,
            VolumeSerialNumber: effectiveVolume.VolumeSerialNumber,
            RootPath: scanResult.TargetPath,
            ScannedAtUtc: scanResult.CompletedAtUtc,
            TotalSizeBytes: scanResult.TotalBytes,
            FileCount: scanResult.TotalFiles,
            DirectoryCount: scanResult.TotalDirectories,
            WarningCount: scanResult.Warnings.Count,
            VolumeLabel: effectiveVolume.VolumeLabel,
            LastDriveLetter: effectiveVolume.DriveLetter,
            FileSystem: effectiveVolume.FileSystem);
    }

    private async Task<ScanResult?> LoadSnapshotTreeInternalAsync(
        long snapshotId,
        IProgress<CatalogSaveProgress>? progress,
        CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        SnapshotSummary? snapshot = null;
        long volumeTotalBytes = 0;

        await using (SqliteCommand snapCmd = connection.CreateCommand())
        {
            snapCmd.CommandText = """
                SELECT
                    s.SnapshotId,
                    s.VolumeSerialNumber,
                    s.RootPath,
                    s.ScannedAtUtc,
                    s.TotalSizeBytes,
                    s.FileCount,
                    s.DirectoryCount,
                    s.WarningCount,
                    v.VolumeLabel,
                    v.LastDriveLetter,
                    v.FileSystem,
                    v.TotalSizeBytes
                FROM Snapshots s
                INNER JOIN Volumes v ON v.VolumeSerialNumber = s.VolumeSerialNumber
                WHERE s.SnapshotId = $snapshotId;
                """;
            snapCmd.Parameters.AddWithValue("$snapshotId", snapshotId);

            await using SqliteDataReader reader = await snapCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            snapshot = new SnapshotSummary(
                SnapshotId: reader.GetInt64(0),
                VolumeSerialNumber: reader.GetString(1),
                RootPath: reader.GetString(2),
                ScannedAtUtc: ParseUtcTimestamp(reader.GetString(3)),
                TotalSizeBytes: reader.GetInt64(4),
                FileCount: reader.GetInt64(5),
                DirectoryCount: reader.GetInt64(6),
                WarningCount: reader.GetInt32(7),
                VolumeLabel: reader.GetString(8),
                LastDriveLetter: reader.GetString(9),
                FileSystem: reader.GetString(10));
            volumeTotalBytes = reader.GetInt64(11);
        }

        long expectedEntries = 1L + snapshot.DirectoryCount + snapshot.FileCount;
        progress?.Report(new CatalogSaveProgress(0, expectedEntries, "오프라인 스냅샷 불러오는 중..."));

        var directoriesByPath = new Dictionary<string, ReconstructedDirectory>(StringComparer.OrdinalIgnoreCase);
        var pendingFiles = new List<ReconstructedFile>();

        await using (SqliteCommand entriesCmd = connection.CreateCommand())
        {
            entriesCmd.CommandText = """
                SELECT
                    FullPath,
                    Name,
                    Extension,
                    IsDirectory,
                    SizeBytes,
                    LastWriteTimeUtc,
                    LastAccessTimeUtc
                FROM FileEntries
                WHERE SnapshotId = $snapshotId;
                """;
            entriesCmd.Parameters.AddWithValue("$snapshotId", snapshotId);

            await using SqliteDataReader reader = await entriesCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            long loaded = 0;
            var stopwatch = Stopwatch.StartNew();
            long lastReportMs = 0;

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if ((loaded % CancellationCheckInterval) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                string fullPath = reader.GetString(0);
                string name = reader.GetString(1);
                string? extension = reader.IsDBNull(2) ? null : reader.GetString(2);
                bool isDirectory = reader.GetInt32(3) != 0;
                long sizeBytes = reader.GetInt64(4);
                DateTime lastWriteUtc = ParseUtcTimestamp(reader.GetString(5));
                DateTime lastAccessUtc = ParseUtcTimestamp(reader.GetString(6));

                if (isDirectory)
                {
                    string key = NormalizeLookupPath(fullPath);
                    directoriesByPath[key] = new ReconstructedDirectory(
                        name: name,
                        fullPath: fullPath,
                        lastWriteUtc: lastWriteUtc,
                        lastAccessUtc: lastAccessUtc,
                        isProtected: _protectedPathPolicy.IsProtected(fullPath));
                }
                else
                {
                    pendingFiles.Add(new ReconstructedFile(
                        Name: name,
                        FullPath: fullPath,
                        Extension: extension,
                        SizeBytes: sizeBytes,
                        LastWriteUtc: lastWriteUtc,
                        LastAccessUtc: lastAccessUtc,
                        IsProtected: _protectedPathPolicy.IsProtected(fullPath)));
                }

                loaded++;
                if (progress is not null && (stopwatch.ElapsedMilliseconds - lastReportMs) >= 100)
                {
                    lastReportMs = stopwatch.ElapsedMilliseconds;
                    progress.Report(new CatalogSaveProgress(
                        loaded,
                        expectedEntries,
                        $"오프라인 항목 로드 중... ({loaded:N0} / {expectedEntries:N0})"));
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        string rootKey = NormalizeLookupPath(snapshot.RootPath);
        if (!directoriesByPath.TryGetValue(rootKey, out ReconstructedDirectory? rootDir))
        {
            string fallbackRootName = Path.GetFileName(rootKey);
            if (string.IsNullOrEmpty(fallbackRootName))
            {
                fallbackRootName = snapshot.RootPath;
            }

            rootDir = new ReconstructedDirectory(
                name: fallbackRootName,
                fullPath: snapshot.RootPath,
                lastWriteUtc: snapshot.ScannedAtUtc,
                lastAccessUtc: snapshot.ScannedAtUtc,
                isProtected: _protectedPathPolicy.IsProtected(snapshot.RootPath));
            directoriesByPath[rootKey] = rootDir;
        }

        // Link child directories to parents
        foreach (KeyValuePair<string, ReconstructedDirectory> pair in directoriesByPath)
        {
            if (pair.Key.Equals(rootKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ReconstructedDirectory parent = ResolveParentDirectory(pair.Value.FullPath, directoriesByPath, rootDir);
            parent.ChildDirectories.Add(pair.Value);
        }

        // Link files to parents
        for (int i = 0; i < pendingFiles.Count; i++)
        {
            ReconstructedFile file = pendingFiles[i];
            ReconstructedDirectory parent = ResolveParentDirectory(file.FullPath, directoriesByPath, rootDir);
            parent.DirectFiles.Add(new FileNode(
                name: file.Name,
                fullPath: file.FullPath,
                isDirectory: false,
                sizeBytes: file.SizeBytes,
                directFilesSizeBytes: file.SizeBytes,
                fileCount: 1,
                directoryCount: 0,
                lastModifiedUtc: file.LastWriteUtc,
                extension: file.Extension,
                isProtected: file.IsProtected,
                children: Array.Empty<FileNode>(),
                lastAccessedUtc: file.LastAccessUtc));
            parent.DirectFilesSizeBytes += file.SizeBytes;
        }

        // Iterative post-order bottom-up build
        FileNode rootNode = BuildTreeBottomUp(rootDir, cancellationToken);

        string driveRoot = string.IsNullOrWhiteSpace(snapshot.LastDriveLetter)
            ? snapshot.RootPath
            : snapshot.LastDriveLetter.EndsWith('\\')
                ? snapshot.LastDriveLetter
                : snapshot.LastDriveLetter + "\\";

        var storedVolume = new VolumeInfo
        {
            RootPath = driveRoot,
            DriveLetter = snapshot.LastDriveLetter,
            VolumeLabel = snapshot.VolumeLabel,
            VolumeSerialNumber = snapshot.VolumeSerialNumber,
            FileSystem = snapshot.FileSystem,
            DriveType = VolumeDriveType.Unknown,
            TotalSizeBytes = volumeTotalBytes,
            AvailableFreeSpaceBytes = 0,
            IsReady = false
        };

        progress?.Report(new CatalogSaveProgress(expectedEntries, expectedEntries, "오프라인 스냅샷 로드 완료"));

        return new ScanResult(
            rootNode: rootNode,
            targetPath: snapshot.RootPath,
            volume: storedVolume,
            totalFiles: rootNode.FileCount,
            totalDirectories: rootNode.DirectoryCount,
            totalBytes: rootNode.SizeBytes,
            skippedErrorCount: snapshot.WarningCount,
            skippedReparsePointCount: 0,
            warnings: Array.Empty<ScanWarning>(),
            startedAtUtc: snapshot.ScannedAtUtc,
            completedAtUtc: snapshot.ScannedAtUtc);
    }

    private static ReconstructedDirectory ResolveParentDirectory(
        string fullPath,
        Dictionary<string, ReconstructedDirectory> directoriesByPath,
        ReconstructedDirectory fallbackRoot)
    {
        string normalized = NormalizeLookupPath(fullPath);
        string? parentPath = Path.GetDirectoryName(normalized);
        if (!string.IsNullOrEmpty(parentPath))
        {
            string parentKey = NormalizeLookupPath(parentPath);
            if (directoriesByPath.TryGetValue(parentKey, out ReconstructedDirectory? parentDir))
            {
                return parentDir;
            }
        }

        return fallbackRoot;
    }

    private static FileNode BuildTreeBottomUp(
        ReconstructedDirectory rootDir,
        CancellationToken cancellationToken)
    {
        var stack = new Stack<(ReconstructedDirectory Dir, bool Visited)>();
        stack.Push((rootDir, false));

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            (ReconstructedDirectory current, bool visited) = stack.Pop();
            if (!visited)
            {
                stack.Push((current, true));
                for (int i = current.ChildDirectories.Count - 1; i >= 0; i--)
                {
                    stack.Push((current.ChildDirectories[i], false));
                }
            }
            else
            {
                int totalChildren = current.ChildDirectories.Count + current.DirectFiles.Count;
                var children = new List<FileNode>(totalChildren);

                long cumulativeBytes = current.DirectFilesSizeBytes;
                long cumulativeFiles = current.DirectFiles.Count;
                long cumulativeDirs = current.ChildDirectories.Count;

                for (int i = 0; i < current.ChildDirectories.Count; i++)
                {
                    FileNode childDirNode = current.ChildDirectories[i].BuiltNode!;
                    cumulativeBytes += childDirNode.SizeBytes;
                    cumulativeFiles += childDirNode.FileCount;
                    cumulativeDirs += childDirNode.DirectoryCount;
                    children.Add(childDirNode);
                }

                for (int i = 0; i < current.DirectFiles.Count; i++)
                {
                    children.Add(current.DirectFiles[i]);
                }

                children.Sort(CompareNodesBySizeDescending);

                current.BuiltNode = new FileNode(
                    name: current.Name,
                    fullPath: current.FullPath,
                    isDirectory: true,
                    sizeBytes: cumulativeBytes,
                    directFilesSizeBytes: current.DirectFilesSizeBytes,
                    fileCount: cumulativeFiles,
                    directoryCount: cumulativeDirs,
                    lastModifiedUtc: current.LastWriteUtc,
                    extension: null,
                    isProtected: current.IsProtected,
                    children: children,
                    lastAccessedUtc: current.LastAccessUtc);

                current.ChildDirectories.Clear();
                current.DirectFiles.Clear();
            }
        }

        return rootDir.BuiltNode!;
    }

    private static int CompareNodesBySizeDescending(FileNode left, FileNode right)
    {
        int sizeCompare = right.SizeBytes.CompareTo(left.SizeBytes);
        if (sizeCompare != 0)
        {
            return sizeCompare;
        }

        if (left.IsDirectory != right.IsDirectory)
        {
            return left.IsDirectory ? -1 : 1;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _options.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = _options.UseConnectionPooling,
            Cache = SqliteCacheMode.Default
        };

        var connection = new SqliteConnection(builder.ToString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using SqliteCommand pragmaCmd = connection.CreateCommand();
        pragmaCmd.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        await pragmaCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return connection;
    }

    private static VolumeInfo ResolveEffectiveVolume(ScanResult scanResult)
    {
        if (scanResult.Volume is not null && !string.IsNullOrWhiteSpace(scanResult.Volume.VolumeSerialNumber))
        {
            return scanResult.Volume;
        }

        string root = Path.GetPathRoot(scanResult.TargetPath) ?? scanResult.TargetPath;
        string driveLetter = root.TrimEnd('\\');
        string fallbackSerial = ComputeFallbackVolumeSerial(root);

        return new VolumeInfo
        {
            RootPath = root,
            DriveLetter = string.IsNullOrEmpty(driveLetter) ? root : driveLetter,
            VolumeLabel = scanResult.Volume?.VolumeLabel ?? string.Empty,
            VolumeSerialNumber = fallbackSerial,
            FileSystem = scanResult.Volume?.FileSystem ?? "Unknown",
            DriveType = scanResult.Volume?.DriveType ?? VolumeDriveType.Unknown,
            TotalSizeBytes = scanResult.Volume?.TotalSizeBytes ?? scanResult.TotalBytes,
            AvailableFreeSpaceBytes = scanResult.Volume?.AvailableFreeSpaceBytes ?? 0,
            IsReady = scanResult.Volume?.IsReady ?? false
        };
    }

    private static string ComputeFallbackVolumeSerial(string seed)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed.ToUpperInvariant()));
        return $"PATH-{Convert.ToHexString(hash.AsSpan(0, 4))}";
    }

    private static string NormalizeLookupPath(string path)
    {
        string trimmed = path.Trim().Replace('/', '\\');
        if (trimmed.Length == 3 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' && trimmed[2] == '\\')
        {
            return trimmed;
        }

        return trimmed.TrimEnd('\\');
    }

    private static string NormalizeExtensionFilter(string extension)
    {
        string trimmed = extension.Trim().TrimStart('*');
        return trimmed.StartsWith('.') ? trimmed.ToLowerInvariant() : "." + trimmed.ToLowerInvariant();
    }

    private static string EscapeLikePattern(string input)
    {
        return input
            .Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);
    }

    private static string FormatUtcTimestamp(DateTime utc)
    {
        DateTime normalized = utc.Kind == DateTimeKind.Utc
            ? utc
            : utc == DateTime.MinValue
                ? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc)
                : utc.ToUniversalTime();
        return normalized.ToString("O", CultureInfo.InvariantCulture);
    }

    private static DateTime ParseUtcTimestamp(string value)
    {
        return DateTime.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out DateTime parsed)
            ? parsed.ToUniversalTime()
            : DateTime.MinValue;
    }

    private sealed class ReconstructedDirectory(
        string name,
        string fullPath,
        DateTime lastWriteUtc,
        DateTime lastAccessUtc,
        bool isProtected)
    {
        public string Name { get; } = name;
        public string FullPath { get; } = fullPath;
        public DateTime LastWriteUtc { get; } = lastWriteUtc;
        public DateTime LastAccessUtc { get; } = lastAccessUtc;
        public bool IsProtected { get; } = isProtected;
        public long DirectFilesSizeBytes { get; set; }
        public List<ReconstructedDirectory> ChildDirectories { get; } = [];
        public List<FileNode> DirectFiles { get; } = [];
        public FileNode? BuiltNode { get; set; }
    }

    private readonly record struct ReconstructedFile(
        string Name,
        string FullPath,
        string? Extension,
        long SizeBytes,
        DateTime LastWriteUtc,
        DateTime LastAccessUtc,
        bool IsProtected);
}
