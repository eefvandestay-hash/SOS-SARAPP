using SQLite;

namespace Spoor.App.Data;

/// <summary>Eén gedeelde SQLite-verbinding, lui geïnitialiseerd.</summary>
public sealed class LocalDatabase(string path)
{
    private const SQLiteOpenFlags Flags =
        SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.SharedCache;

    private readonly SQLiteAsyncConnection _connection = new(path, Flags);
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public string Path { get; } = path;

    /// <summary>Alles wissen (alleen voor de demo/testen).</summary>
    public async Task ResetAsync()
    {
        var db = await GetAsync();
        await db.DeleteAllAsync<EntityRow>();
        await db.DeleteAllAsync<OutboxRow>();
        await db.DeleteAllAsync<TrackPointRow>();
        await db.DeleteAllAsync<TrackUploadRow>();
        await db.DeleteAllAsync<UploadRow>();
        await db.DeleteAllAsync<SyncStateRow>();
    }

    public async Task<SQLiteAsyncConnection> GetAsync()
    {
        if (_initialized) return _connection;

        await _initLock.WaitAsync();
        try
        {
            if (!_initialized)
            {
                // WAL: schrijven (GPS-punten) blokkeert lezen (schermen) niet, en is robuuster bij crashes.
                await _connection.EnableWriteAheadLoggingAsync();
                await _connection.CreateTablesAsync<EntityRow, OutboxRow, TrackPointRow, TrackUploadRow>();
                await _connection.CreateTablesAsync<UploadRow, SyncStateRow>();
                _initialized = true;
            }
        }
        finally
        {
            _initLock.Release();
        }
        return _connection;
    }
}
