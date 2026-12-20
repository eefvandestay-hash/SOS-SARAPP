using Microsoft.Data.Sqlite;

namespace Spoor.Server.Storage;

/// <summary>SQLite-bestand op schijf (productie). De logica staat in <see cref="AdoSyncStore"/>.</summary>
public sealed class SqliteSyncStore(string path)
    : AdoSyncStore(() => new SqliteConnection(new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Cache = SqliteCacheMode.Shared,
    }.ToString()));
