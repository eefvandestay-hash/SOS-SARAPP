using System.Data.Common;
using System.Globalization;
using Spoor.Core.Common;
using Spoor.Core.Domain;
using Spoor.Core.Sync;

namespace Spoor.Server.Storage;

/// <summary>
/// SQL-opslag via standaard ADO.NET (los van de database-driver). Eén verbinding, schrijven achter een slot:
/// ruim voldoende voor tientallen zoekers en eenvoudig te begrijpen.
/// </summary>
public class AdoSyncStore : ISyncStore, IAsyncDisposable
{
    private readonly DbConnection _db;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private bool _initialized;

    protected AdoSyncStore(Func<DbConnection> connectionFactory) => _db = connectionFactory();

    public static readonly string[] Schema =
    [
        "PRAGMA journal_mode=WAL",
        """
        CREATE TABLE IF NOT EXISTS entities (
            id TEXT PRIMARY KEY, type TEXT NOT NULL, op TEXT, rev INTEGER NOT NULL,
            seq INTEGER NOT NULL UNIQUE, deleted INTEGER NOT NULL, json TEXT NOT NULL)
        """,
        "CREATE INDEX IF NOT EXISTS ix_entities_op_seq ON entities(op, seq)",
        "CREATE INDEX IF NOT EXISTS ix_entities_type_op ON entities(type, op)",
        "CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value INTEGER NOT NULL)",
        "INSERT OR IGNORE INTO meta(key, value) VALUES ('seq', 0)",
        """
        CREATE TABLE IF NOT EXISTS track_points (
            track TEXT NOT NULL, seq INTEGER NOT NULL, op TEXT NOT NULL, ts INTEGER NOT NULL,
            lat REAL NOT NULL, lon REAL NOT NULL, alt REAL, acc REAL, spd REAL, brg REAL,
            PRIMARY KEY (track, seq))
        """,
        "CREATE INDEX IF NOT EXISTS ix_track_points_op ON track_points(op, track)",
        """
        CREATE TABLE IF NOT EXISTS tokens (
            hash TEXT PRIMARY KEY, member TEXT, device TEXT, op TEXT, roles INTEGER NOT NULL, expires INTEGER NOT NULL)
        """,
        "CREATE TABLE IF NOT EXISTS join_codes (op TEXT PRIMARY KEY, code TEXT NOT NULL UNIQUE)",
    ];

    private async Task<DbConnection> OpenAsync()
    {
        if (_initialized) return _db;
        await _db.OpenAsync();
        foreach (var sql in Schema) await ExecAsync(sql);
        _initialized = true;
        return _db;
    }

    // ---------- Entiteiten ----------

    public async Task<StoredEntity?> GetAsync(Guid id)
    {
        await _lock.WaitAsync();
        try
        {
            await OpenAsync();
            await using var r = await QueryAsync("SELECT type, id, op, rev, seq, deleted, json FROM entities WHERE id = $id",
                ("$id", Text(id)));
            return await r.ReadAsync() ? ReadEntity(r) : null;
        }
        finally { _lock.Release(); }
    }

    public async Task<long> SaveAsync(Entity entity, Guid? operationId)
    {
        await _lock.WaitAsync();
        try
        {
            await OpenAsync();
            await using var tx = await _db.BeginTransactionAsync();
            long seq = Convert.ToInt64(await ScalarAsync("UPDATE meta SET value = value + 1 WHERE key = 'seq' RETURNING value", tx));
            entity.ServerSequence = seq;
            await ExecAsync("""
                INSERT INTO entities(id, type, op, rev, seq, deleted, json) VALUES ($id, $type, $op, $rev, $seq, $del, $json)
                ON CONFLICT(id) DO UPDATE SET type = excluded.type, op = excluded.op, rev = excluded.rev,
                    seq = excluded.seq, deleted = excluded.deleted, json = excluded.json
                """, tx,
                ("$id", Text(entity.Id)), ("$type", EntityRegistry.Get(entity.GetType()).Name),
                ("$op", Text(operationId)), ("$rev", entity.Revision), ("$seq", seq),
                ("$del", entity.IsDeleted ? 1 : 0), ("$json", SpoorJson.Serialize<object>(entity)));
            await tx.CommitAsync();
            return seq;
        }
        finally { _lock.Release(); }
    }

    public async Task<IReadOnlyList<StoredEntity>> ChangesSinceAsync(long sinceSequence, Guid operationId, int max)
    {
        return await ReadEntitiesAsync(
            "SELECT type, id, op, rev, seq, deleted, json FROM entities WHERE op = $op AND seq > $since ORDER BY seq LIMIT $max",
            ("$op", Text(operationId)), ("$since", sinceSequence), ("$max", max));
    }

    public Task<IReadOnlyList<StoredEntity>> ListAsync(string entityType, Guid operationId) =>
        ReadEntitiesAsync("SELECT type, id, op, rev, seq, deleted, json FROM entities WHERE type = $type AND op = $op ORDER BY seq",
            ("$type", entityType), ("$op", Text(operationId)));

    public Task<IReadOnlyList<StoredEntity>> ListAllOfTypeAsync(string entityType) =>
        ReadEntitiesAsync("SELECT type, id, op, rev, seq, deleted, json FROM entities WHERE type = $type ORDER BY seq",
            ("$type", entityType));

    private async Task<IReadOnlyList<StoredEntity>> ReadEntitiesAsync(string sql, params (string, object?)[] args)
    {
        await _lock.WaitAsync();
        try
        {
            await OpenAsync();
            var list = new List<StoredEntity>();
            await using var r = await QueryAsync(sql, args);
            while (await r.ReadAsync()) list.Add(ReadEntity(r));
            return list;
        }
        finally { _lock.Release(); }
    }

    private static StoredEntity ReadEntity(DbDataReader r) => new(
        r.GetString(0),
        Guid.Parse(r.GetString(1)),
        r.IsDBNull(2) ? null : Guid.Parse(r.GetString(2)),
        r.GetInt32(3),
        r.GetInt64(4),
        r.GetInt64(5) != 0,
        r.GetString(6));

    // ---------- GPS-punten ----------

    public async Task<int> AppendTrackPointsAsync(Guid trackId, Guid operationId, IReadOnlyList<TrackPoint> points)
    {
        await _lock.WaitAsync();
        try
        {
            await OpenAsync();
            await using var tx = await _db.BeginTransactionAsync();
            foreach (var p in points)
            {
                await ExecAsync("""
                    INSERT OR IGNORE INTO track_points(track, seq, op, ts, lat, lon, alt, acc, spd, brg)
                    VALUES ($t, $s, $op, $ts, $lat, $lon, $alt, $acc, $spd, $brg)
                    """, tx,
                    ("$t", Text(trackId)), ("$s", p.Sequence), ("$op", Text(operationId)),
                    ("$ts", p.Timestamp.ToUnixTimeMilliseconds()), ("$lat", p.Latitude), ("$lon", p.Longitude),
                    ("$alt", p.AltitudeMeters), ("$acc", p.AccuracyMeters), ("$spd", p.SpeedMetersPerSecond),
                    ("$brg", p.BearingDegrees));
            }
            var max = await ScalarAsync("SELECT COALESCE(MAX(seq), -1) FROM track_points WHERE track = $t", tx, ("$t", Text(trackId)));
            await tx.CommitAsync();
            return Convert.ToInt32(max, CultureInfo.InvariantCulture);
        }
        finally { _lock.Release(); }
    }

    public async Task<IReadOnlyList<TrackPoint>> GetTrackPointsAsync(Guid trackId)
    {
        await _lock.WaitAsync();
        try
        {
            await OpenAsync();
            var list = new List<TrackPoint>();
            await using var r = await QueryAsync(
                "SELECT track, seq, ts, lat, lon, alt, acc, spd, brg FROM track_points WHERE track = $t ORDER BY seq",
                ("$t", Text(trackId)));
            while (await r.ReadAsync()) list.Add(ReadPoint(r));
            return list;
        }
        finally { _lock.Release(); }
    }

    public async Task<IReadOnlyList<StoredPoint>> LatestPointsAsync(Guid operationId)
    {
        await _lock.WaitAsync();
        try
        {
            await OpenAsync();
            var list = new List<StoredPoint>();
            await using var r = await QueryAsync("""
                SELECT tp.track, tp.seq, tp.ts, tp.lat, tp.lon, tp.alt, tp.acc, tp.spd, tp.brg
                FROM track_points tp
                JOIN (SELECT track, MAX(seq) AS m FROM track_points WHERE op = $op GROUP BY track) x
                  ON tp.track = x.track AND tp.seq = x.m
                """, ("$op", Text(operationId)));
            while (await r.ReadAsync())
            {
                var p = ReadPoint(r);
                list.Add(new StoredPoint(p.TrackId, p));
            }
            return list;
        }
        finally { _lock.Release(); }
    }

    private static TrackPoint ReadPoint(DbDataReader r) => new()
    {
        TrackId = Guid.Parse(r.GetString(0)),
        Sequence = r.GetInt32(1),
        Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)),
        Latitude = r.GetDouble(3),
        Longitude = r.GetDouble(4),
        AltitudeMeters = r.IsDBNull(5) ? null : r.GetDouble(5),
        AccuracyMeters = r.IsDBNull(6) ? null : r.GetDouble(6),
        SpeedMetersPerSecond = r.IsDBNull(7) ? null : r.GetDouble(7),
        BearingDegrees = r.IsDBNull(8) ? null : r.GetDouble(8),
    };

    // ---------- Tokens en aanmeldcodes ----------

    public async Task SaveTokenAsync(TokenRecord t)
    {
        await _lock.WaitAsync();
        try
        {
            await OpenAsync();
            await ExecAsync("INSERT OR REPLACE INTO tokens(hash, member, device, op, roles, expires) VALUES ($h, $m, $d, $op, $r, $e)",
                null, ("$h", t.Hash), ("$m", Text(t.MemberId)), ("$d", Text(t.DeviceId)), ("$op", Text(t.OperationId)),
                ("$r", (int)t.Roles), ("$e", t.ExpiresAt.ToUnixTimeSeconds()));
        }
        finally { _lock.Release(); }
    }

    public async Task<TokenRecord?> FindTokenAsync(string hash)
    {
        await _lock.WaitAsync();
        try
        {
            await OpenAsync();
            await using var r = await QueryAsync("SELECT hash, member, device, op, roles, expires FROM tokens WHERE hash = $h", ("$h", hash));
            if (!await r.ReadAsync()) return null;
            return new TokenRecord(r.GetString(0), OptGuid(r, 1), OptGuid(r, 2), OptGuid(r, 3),
                (MemberRole)r.GetInt32(4), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(5)));
        }
        finally { _lock.Release(); }
    }

    public async Task SetJoinCodeAsync(Guid operationId, string code)
    {
        await _lock.WaitAsync();
        try
        {
            await OpenAsync();
            await ExecAsync("INSERT OR REPLACE INTO join_codes(op, code) VALUES ($op, $c)", null, ("$op", Text(operationId)), ("$c", code));
        }
        finally { _lock.Release(); }
    }

    public async Task<Guid?> FindOperationByJoinCodeAsync(string code)
    {
        await _lock.WaitAsync();
        try
        {
            await OpenAsync();
            var v = await ScalarAsync("SELECT op FROM join_codes WHERE code = $c", null, ("$c", code));
            return v is string s ? Guid.Parse(s) : null;
        }
        finally { _lock.Release(); }
    }

    public async Task<string?> GetJoinCodeAsync(Guid operationId)
    {
        await _lock.WaitAsync();
        try
        {
            await OpenAsync();
            return await ScalarAsync("SELECT code FROM join_codes WHERE op = $op", null, ("$op", Text(operationId))) as string;
        }
        finally { _lock.Release(); }
    }

    // ---------- Hulp ----------

    private static string? Text(Guid? g) => g?.ToString("D");

    private static Guid? OptGuid(DbDataReader r, int i) => r.IsDBNull(i) ? null : Guid.Parse(r.GetString(i));

    private DbCommand Command(string sql, DbTransaction? tx, (string Name, object? Value)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (name, value) in args)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        return cmd;
    }

    private async Task ExecAsync(string sql, DbTransaction? tx = null, params (string, object?)[] args)
    {
        await using var cmd = Command(sql, tx, args);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<object?> ScalarAsync(string sql, DbTransaction? tx, params (string, object?)[] args)
    {
        await using var cmd = Command(sql, tx, args);
        var v = await cmd.ExecuteScalarAsync();
        return v is DBNull ? null : v;
    }

    private async Task<DbDataReader> QueryAsync(string sql, params (string, object?)[] args)
    {
        var cmd = Command(sql, null, args);
        return await cmd.ExecuteReaderAsync(System.Data.CommandBehavior.Default);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
