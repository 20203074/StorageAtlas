using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Infrastructure.Catalog;

/// <summary>
/// SQLite-backed SHA-256 hash cache stored in catalog.db (FileHashCache table).
/// Uses WAL mode, chunked batch lookups, and transactional batch upserts.
/// </summary>
public sealed class SqliteFileHashCacheRepository : IFileHashCacheRepository
{
    private const int LookupBatchSize = 500;
    private readonly SqliteCatalogOptions _options;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public SqliteFileHashCacheRepository(SqliteCatalogOptions? options = null)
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

    public async Task<IReadOnlyDictionary<string, FileHashCacheEntry>> GetByPathsAsync(
        IReadOnlyList<string> fullPaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fullPaths);
        var result = new Dictionary<string, FileHashCacheEntry>(StringComparer.OrdinalIgnoreCase);

        if (fullPaths.Count == 0)
        {
            return result;
        }

        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        var distinctPaths = new List<string>(fullPaths.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < fullPaths.Count; i++)
        {
            string path = fullPaths[i];
            if (!string.IsNullOrWhiteSpace(path) && seen.Add(path))
            {
                distinctPaths.Add(path);
            }
        }

        if (distinctPaths.Count == 0)
        {
            return result;
        }

        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        for (int offset = 0; offset < distinctPaths.Count; offset += LookupBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int count = Math.Min(LookupBatchSize, distinctPaths.Count - offset);
            await using SqliteCommand command = connection.CreateCommand();
            var sql = new StringBuilder("""
                SELECT
                    FullPath,
                    SizeBytes,
                    LastWriteTimeUtcTicks,
                    PartialSha256,
                    FullSha256,
                    UpdatedAtUtc
                FROM FileHashCache
                WHERE FullPath IN (
                """);

            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    sql.Append(',');
                }

                string paramName = $"$p{i}";
                sql.Append(paramName);
                command.Parameters.AddWithValue(paramName, distinctPaths[offset + i]);
            }

            sql.Append(");");
            command.CommandText = sql.ToString();

            await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string fullPath = reader.GetString(0);
                result[fullPath] = new FileHashCacheEntry(
                    FullPath: fullPath,
                    SizeBytes: reader.GetInt64(1),
                    LastWriteTimeUtcTicks: reader.GetInt64(2),
                    PartialSha256: reader.IsDBNull(3) ? null : reader.GetString(3),
                    FullSha256: reader.IsDBNull(4) ? null : reader.GetString(4),
                    UpdatedAtUtc: ParseUtcTimestamp(reader.GetString(5)));
            }
        }

        return result;
    }

    public async Task UpsertBatchAsync(
        IReadOnlyList<FileHashCacheEntry> entries,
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

        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO FileHashCache (
                    FullPath,
                    SizeBytes,
                    LastWriteTimeUtcTicks,
                    PartialSha256,
                    FullSha256,
                    UpdatedAtUtc
                )
                VALUES (
                    $fullPath,
                    $sizeBytes,
                    $lastWriteTicks,
                    $partialSha256,
                    $fullSha256,
                    $updatedAtUtc
                )
                ON CONFLICT(FullPath) DO UPDATE SET
                    SizeBytes             = excluded.SizeBytes,
                    LastWriteTimeUtcTicks = excluded.LastWriteTimeUtcTicks,
                    PartialSha256         = COALESCE(
                                                excluded.PartialSha256,
                                                CASE
                                                    WHEN FileHashCache.SizeBytes = excluded.SizeBytes
                                                     AND FileHashCache.LastWriteTimeUtcTicks = excluded.LastWriteTimeUtcTicks
                                                    THEN FileHashCache.PartialSha256
                                                    ELSE NULL
                                                END),
                    FullSha256            = COALESCE(
                                                excluded.FullSha256,
                                                CASE
                                                    WHEN FileHashCache.SizeBytes = excluded.SizeBytes
                                                     AND FileHashCache.LastWriteTimeUtcTicks = excluded.LastWriteTimeUtcTicks
                                                    THEN FileHashCache.FullSha256
                                                    ELSE NULL
                                                END),
                    UpdatedAtUtc          = excluded.UpdatedAtUtc;
                """;

            SqliteParameter pFullPath = command.Parameters.Add("$fullPath", SqliteType.Text);
            SqliteParameter pSizeBytes = command.Parameters.Add("$sizeBytes", SqliteType.Integer);
            SqliteParameter pLastWriteTicks = command.Parameters.Add("$lastWriteTicks", SqliteType.Integer);
            SqliteParameter pPartial = command.Parameters.Add("$partialSha256", SqliteType.Text);
            SqliteParameter pFull = command.Parameters.Add("$fullSha256", SqliteType.Text);
            SqliteParameter pUpdatedAt = command.Parameters.Add("$updatedAtUtc", SqliteType.Text);

            command.Prepare();

            for (int i = 0; i < entries.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileHashCacheEntry entry = entries[i];

                pFullPath.Value = entry.FullPath;
                pSizeBytes.Value = Math.Max(0L, entry.SizeBytes);
                pLastWriteTicks.Value = entry.LastWriteTimeUtcTicks;
                pPartial.Value = entry.PartialSha256 is null ? DBNull.Value : entry.PartialSha256;
                pFull.Value = entry.FullSha256 is null ? DBNull.Value : entry.FullSha256;
                pUpdatedAt.Value = FormatUtcTimestamp(entry.UpdatedAtUtc);

                command.ExecuteNonQuery();
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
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
