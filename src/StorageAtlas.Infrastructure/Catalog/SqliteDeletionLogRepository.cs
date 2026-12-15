using System.Globalization;
using Microsoft.Data.Sqlite;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Infrastructure.Catalog;

/// <summary>
/// Persists and queries audit logs of Recycle Bin deletion requests in SQLite catalog.db.
/// </summary>
public sealed class SqliteDeletionLogRepository : IDeletionLogRepository
{
    private readonly SqliteCatalogOptions _options;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public SqliteDeletionLogRepository(SqliteCatalogOptions? options = null)
    {
        _options = options ?? SqliteCatalogOptions.CreateDefault();
        if (string.IsNullOrWhiteSpace(_options.DatabasePath))
        {
            throw new ArgumentException("Catalog database path must not be empty.", nameof(options));
        }
    }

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
                """;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task AppendLogsAsync(
        IReadOnlyList<DeletionLogEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
        {
            return;
        }

        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        await using (SqliteCommand cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = """
                INSERT INTO DeletionLogs (
                    DeletedAtUtc,
                    FullPath,
                    SizeBytes,
                    VolumeSerialNumber,
                    Status,
                    Reason
                )
                VALUES (
                    $deletedAtUtc,
                    $fullPath,
                    $sizeBytes,
                    $volumeSerialNumber,
                    $status,
                    $reason
                );
                """;

            SqliteParameter pDeletedAt = cmd.Parameters.Add("$deletedAtUtc", SqliteType.Text);
            SqliteParameter pFullPath = cmd.Parameters.Add("$fullPath", SqliteType.Text);
            SqliteParameter pSizeBytes = cmd.Parameters.Add("$sizeBytes", SqliteType.Integer);
            SqliteParameter pVolumeSerial = cmd.Parameters.Add("$volumeSerialNumber", SqliteType.Text);
            SqliteParameter pStatus = cmd.Parameters.Add("$status", SqliteType.Text);
            SqliteParameter pReason = cmd.Parameters.Add("$reason", SqliteType.Text);

            cmd.Prepare();

            for (int i = 0; i < entries.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DeletionLogEntry entry = entries[i];

                pDeletedAt.Value = FormatUtcTimestamp(entry.DeletedAtUtc);
                pFullPath.Value = entry.FullPath;
                pSizeBytes.Value = Math.Max(0L, entry.SizeBytes);
                pVolumeSerial.Value = entry.VolumeSerialNumber ?? string.Empty;
                pStatus.Value = entry.Status.ToString();
                pReason.Value = entry.Reason ?? string.Empty;

                cmd.ExecuteNonQuery();
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DeletionLogEntry>> GetRecentLogsAsync(
        int maxCount = 500,
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        int limit = Math.Clamp(maxCount, 1, 5_000);

        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                LogId,
                DeletedAtUtc,
                FullPath,
                SizeBytes,
                VolumeSerialNumber,
                Status,
                Reason
            FROM DeletionLogs
            ORDER BY DeletedAtUtc DESC, LogId DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var logs = new List<DeletionLogEntry>();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string statusText = reader.GetString(5);
            DeleteItemStatus status = Enum.TryParse(statusText, ignoreCase: true, out DeleteItemStatus parsed)
                ? parsed
                : DeleteItemStatus.Failed;

            logs.Add(new DeletionLogEntry(
                LogId: reader.GetInt64(0),
                DeletedAtUtc: ParseUtcTimestamp(reader.GetString(1)),
                FullPath: reader.GetString(2),
                SizeBytes: reader.GetInt64(3),
                VolumeSerialNumber: reader.GetString(4),
                Status: status,
                Reason: reader.GetString(6)));
        }

        return logs;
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
        pragmaCmd.CommandText = "PRAGMA busy_timeout = 5000;";
        await pragmaCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return connection;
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
}
