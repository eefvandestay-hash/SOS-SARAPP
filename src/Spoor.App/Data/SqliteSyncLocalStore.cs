using Spoor.App.Services;
using Spoor.Core.Common;
using Spoor.Core.Domain;
using Spoor.Core.Sync;

namespace Spoor.App.Data;

/// <summary>
/// De lokale kant van de sync op SQLite. Zelfde regels als de geteste geheugenversie:
/// een record met openstaande lokale wijziging wordt bij ophalen niet overschreven.
/// </summary>
public sealed class SqliteSyncLocalStore(LocalDatabase database) : ISyncLocalStore
{
    private const string CursorKey = "pull_cursor";

    public async Task<IReadOnlyList<OutboxItem>> GetDueOutboxAsync(DateTimeOffset now, int max)
    {
        var db = await database.GetAsync();
        long nowTicks = Ticks.From(now);
        var rows = await db.Table<OutboxRow>()
            .Where(o => o.NextAttemptAtTicks <= nowTicks)
            .OrderBy(o => o.Id)
            .Take(max)
            .ToListAsync();
        return rows.Select(ToItem).ToList();
    }

    public async Task MarkAcceptedAsync(OutboxItem item, int serverRevision, long serverSequence)
    {
        var db = await database.GetAsync();
        await db.RunInTransactionAsync(conn =>
        {
            conn.Delete<OutboxRow>(item.Id);
            var row = conn.Find<EntityRow>(item.EntityId);
            if (row is null) return;
            row.ServerRevision = serverRevision;
            row.ServerSequence = serverSequence;
            conn.Update(row);
        });
    }

    public async Task ApplyServerVersionAsync(string entityType, Guid id, int revision, long? sequence, bool isDeleted,
        string payloadJson, bool fromPushResult)
    {
        var db = await database.GetAsync();
        Guid? operationId = OperationIdOf(entityType, payloadJson);
        long updatedAt = Ticks.From(DateTimeOffset.UtcNow);

        await db.RunInTransactionAsync(conn =>
        {
            var pending = conn.Table<OutboxRow>().Where(o => o.EntityId == id).FirstOrDefault();
            if (pending is not null)
            {
                if (!fromPushResult) return;
                conn.Delete<OutboxRow>(pending.Id);
            }

            conn.InsertOrReplace(new EntityRow
            {
                Id = id,
                EntityType = entityType,
                OperationId = operationId,
                Revision = revision,
                ServerRevision = revision,
                ServerSequence = sequence,
                UpdatedAtTicks = updatedAt,
                IsDeleted = isDeleted,
                Json = payloadJson,
            });
        });
    }

    public async Task DropOutboxAsync(OutboxItem item)
    {
        var db = await database.GetAsync();
        await db.RunInTransactionAsync(conn =>
        {
            conn.Delete<OutboxRow>(item.Id);
            // Geweigerd nieuw record (bestaat niet op de server): lokaal ook weg.
            var row = conn.Find<EntityRow>(item.EntityId);
            if (row is not null && row.ServerRevision == 0) conn.Delete<EntityRow>(item.EntityId);
        });
    }

    public async Task UpdateOutboxAsync(OutboxItem item)
    {
        var db = await database.GetAsync();
        var row = await db.FindAsync<OutboxRow>(item.Id);
        if (row is null) return;
        row.Attempts = item.Attempts;
        row.NextAttemptAtTicks = Ticks.From(item.NextAttemptAt);
        row.LastError = item.LastError;
        await db.UpdateAsync(row);
    }

    // ---------- GPS-punten ----------

    public async Task<IReadOnlyList<Guid>> GetTracksWithPendingPointsAsync()
    {
        var db = await database.GetAsync();
        var states = (await db.Table<TrackUploadRow>().ToListAsync()).ToDictionary(s => s.TrackId, s => s.LastConfirmedSequence);
        var maxima = await db.QueryAsync<TrackMax>(
            "SELECT TrackId, MAX(Sequence) AS MaxSequence FROM track_points GROUP BY TrackId");
        return maxima.Where(m => m.MaxSequence > states.GetValueOrDefault(m.TrackId, -1)).Select(m => m.TrackId).ToList();
    }

    public async Task<IReadOnlyList<TrackPoint>> GetUnconfirmedPointsAsync(Guid trackId, int max)
    {
        var db = await database.GetAsync();
        int confirmed = (await db.FindAsync<TrackUploadRow>(trackId))?.LastConfirmedSequence ?? -1;
        var rows = await db.Table<TrackPointRow>()
            .Where(r => r.TrackId == trackId && r.Sequence > confirmed)
            .OrderBy(r => r.Sequence)
            .Take(max)
            .ToListAsync();
        return rows.Select(r => new TrackPoint
        {
            TrackId = r.TrackId,
            Sequence = r.Sequence,
            Timestamp = Ticks.To(r.TimestampTicks),
            Latitude = r.Latitude,
            Longitude = r.Longitude,
            AltitudeMeters = r.AltitudeMeters,
            AccuracyMeters = r.AccuracyMeters,
            SpeedMetersPerSecond = r.SpeedMetersPerSecond,
            BearingDegrees = r.BearingDegrees,
        }).ToList();
    }

    public async Task ConfirmPointsAsync(Guid trackId, int highestSequence)
    {
        var db = await database.GetAsync();
        var state = await db.FindAsync<TrackUploadRow>(trackId) ?? new TrackUploadRow { TrackId = trackId };
        if (highestSequence <= state.LastConfirmedSequence) return;
        state.LastConfirmedSequence = highestSequence;
        state.LastUploadAtTicks = Ticks.From(DateTimeOffset.UtcNow);
        await db.InsertOrReplaceAsync(state);
    }

    // ---------- Cursor ----------

    public async Task<long> GetCursorAsync()
    {
        var db = await database.GetAsync();
        return (await db.FindAsync<SyncStateRow>(CursorKey))?.Value ?? 0;
    }

    public async Task SetCursorAsync(long sequence)
    {
        var db = await database.GetAsync();
        await db.InsertOrReplaceAsync(new SyncStateRow { Key = CursorKey, Value = sequence });
    }

    // ---------- Foto's ----------

    public async Task<IReadOnlyList<PendingUpload>> GetPendingUploadsAsync()
    {
        var db = await database.GetAsync();
        string type = nameof(Attachment);
        var rows = await db.Table<EntityRow>().Where(r => r.EntityType == type && !r.IsDeleted).ToListAsync();
        var uploaded = (await db.Table<UploadRow>().ToListAsync()).Select(u => u.AttachmentId).ToHashSet();

        var list = new List<PendingUpload>();
        foreach (var row in rows.Where(r => !uploaded.Contains(r.Id)))
        {
            var a = SpoorJson.Deserialize<Attachment>(row.Json);
            // Alleen foto's die op dit toestel gemaakt zijn (bestand aanwezig).
            if (File.Exists(MediaStore.PathFor(a.OperationId, a.FileName)))
                list.Add(new PendingUpload(a.Id, a.ContentType, a.Sha256));
        }
        return list;
    }

    public async Task<Stream?> OpenAttachmentAsync(Guid attachmentId)
    {
        var db = await database.GetAsync();
        var row = await db.FindAsync<EntityRow>(attachmentId);
        if (row is null) return null;
        var a = SpoorJson.Deserialize<Attachment>(row.Json);
        string path = MediaStore.PathFor(a.OperationId, a.FileName);
        return File.Exists(path) ? File.OpenRead(path) : null;
    }

    public async Task MarkUploadedAsync(Guid attachmentId)
    {
        var db = await database.GetAsync();
        await db.InsertOrReplaceAsync(new UploadRow { AttachmentId = attachmentId, UploadedAtTicks = Ticks.From(DateTimeOffset.UtcNow) });
    }

    // ---------- Hulp ----------

    private static OutboxItem ToItem(OutboxRow r) => new()
    {
        Id = r.Id,
        EntityType = r.EntityType,
        EntityId = r.EntityId,
        OperationId = r.OperationId,
        Kind = (ChangeKind)r.Kind,
        BaseRevision = r.BaseRevision,
        PayloadJson = r.PayloadJson,
        SyncOrder = r.SyncOrder,
        CreatedAt = Ticks.To(r.CreatedAtTicks),
        ClientUpdatedAt = Ticks.To(r.ClientUpdatedAtTicks),
        Attempts = r.Attempts,
        NextAttemptAt = Ticks.To(r.NextAttemptAtTicks),
        LastError = r.LastError,
    };

    private static Guid? OperationIdOf(string entityType, string json)
    {
        try
        {
            var entity = SpoorJson.Deserialize(json, EntityRegistry.Get(entityType).Type);
            return entity switch
            {
                OperationEntity oe => oe.OperationId,
                Operation o => o.Id,
                _ => null,
            };
        }
        catch (Exception) { return null; }
    }

    private sealed class TrackMax
    {
        public Guid TrackId { get; set; }
        public int MaxSequence { get; set; }
    }
}
