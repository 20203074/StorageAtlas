namespace StorageAtlas.Infrastructure.Catalog;

public sealed record SqliteCatalogOptions
{
    public required string DatabasePath { get; init; }

    /// <summary>
    /// Enables SQLite connection pooling (set to false in unit tests to release file locks immediately).
    /// </summary>
    public bool UseConnectionPooling { get; init; } = true;

    public static SqliteCatalogOptions CreateDefault()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string dbPath = Path.Combine(localAppData, "StorageAtlas", "catalog.db");
        return new SqliteCatalogOptions { DatabasePath = dbPath };
    }
}
