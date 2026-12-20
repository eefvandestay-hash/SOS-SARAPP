using Spoor.Core.Common;
using Spoor.Core.Domain;
using Spoor.Core.Sync;

namespace Spoor.Server.Tests;

/// <summary>
/// Lokale opslag van een gesimuleerde telefoon, met dezelfde regels als de app (EntityStore):
/// opslaan + wachtrij in één stap, BaseRevision = laatst bekende serverrevisie, samenvoegen in de wachtrij.
/// </summary>
public sealed class MemoryLocalStore : ISyncLocalStore
{
    private sealed class Row
    {
        public required string Type;
        public required string Json;
        public int Revision;
        public int ServerRevision;
        public long? ServerSequence;
        public bool IsDeleted;
    }

    private readonly Dictionary<Guid, Row> _rows = [];
    private readonly List<OutboxItem> _outbox = [];
    private readonly Dictionary<Guid, List<TrackPoint>> _points = [];
    private readonly Dictionary<Guid, int> _confirmed = [];
    private readonly Dictionary<Guid, byte[]> _files = [];
    private readonly HashSet<Guid> _uploaded = [];
    private long _cursor;
    private long _outboxId;

    public int OutboxCount => _outbox.Count;

    // ---------- Gebruikt door de "app" in de tests ----------

    public void Save<T>(T entity) where T : Entity
    {
        var reg = EntityRegistry.Get(typeof(T));
        string json = SpoorJson.Serialize(entity);
        _rows.TryGetValue(entity.Id, out var existing);
        int serverRev = existing?.ServerRevision ?? 0;
        _rows[entity.Id] = new Row
        {
            Type = reg.Name, Json = json, Revision = entity.Revision, ServerRevision = serverRev,
            ServerSequence = existing?.ServerSequence, IsDeleted = entity.IsDeleted,
        };

        var pending = _outbox.FirstOrDefault(o => o.EntityId == entity.Id);
        var item = new OutboxItem
        {
            Id = ++_outboxId, EntityType = reg.Name, EntityId = entity.Id,
            OperationId = (entity as OperationEntity)?.OperationId,
            Kind = entity.IsDeleted ? ChangeKind.Delete : ChangeKind.Upsert,
            BaseRevision = serverRev, PayloadJson = json, SyncOrder = reg.Order, ClientUpdatedAt = entity.UpdatedAt,
        };
        if (pending is not null) pending.Absorb(item); else _outbox.Add(item);
    }

    public T? Get<T>(Guid id) where T : Entity =>
        _rows.TryGetValue(id, out var r) && !r.IsDeleted ? SpoorJson.Deserialize<T>(r.Json) : null;

    public List<T> All<T>() where T : Entity
    {
        string type = EntityRegistry.Get(typeof(T)).Name;
        return _rows.Values.Where(r => r.Type == type && !r.IsDeleted).Select(r => SpoorJson.Deserialize<T>(r.Json)).ToList();
    }

    public void AddPoint(TrackPoint p)
    {
        if (!_points.TryGetValue(p.TrackId, out var list)) _points[p.TrackId] = list = [];
        list.Add(p);
    }

    public void AddFile(Guid attachmentId, byte[] data) => _files[attachmentId] = data;

    public void ForgetPointConfirmations() => _confirmed.Clear();

    public bool IsUploaded(Guid id) => _uploaded.Contains(id);

    // ---------- ISyncLocalStore ----------

    public Task<IReadOnlyList<OutboxItem>> GetDueOutboxAsync(DateTimeOffset now, int max) =>
        Task.FromResult<IReadOnlyList<OutboxItem>>(_outbox.Where(o => o.NextAttemptAt <= now).Take(max).ToList());

    public Task MarkAcceptedAsync(OutboxItem item, int serverRevision, long serverSequence)
    {
        _outbox.Remove(item);
        if (_rows.TryGetValue(item.EntityId, out var r))
        {
            r.ServerRevision = serverRevision;
            r.ServerSequence = serverSequence;
        }
        return Task.CompletedTask;
    }

    public Task ApplyServerVersionAsync(string entityType, Guid id, int revision, long? sequence, bool isDeleted,
        string payloadJson, bool fromPushResult)
    {
        var pending = _outbox.FirstOrDefault(o => o.EntityId == id);
        if (pending is not null)
        {
            if (!fromPushResult) return Task.CompletedTask; // lokale wijziging gaat voor; server beslist bij push
            _outbox.Remove(pending);
        }
        _rows[id] = new Row
        {
            Type = entityType, Json = payloadJson, Revision = revision, ServerRevision = revision,
            ServerSequence = sequence, IsDeleted = isDeleted,
        };
        return Task.CompletedTask;
    }

    public Task DropOutboxAsync(OutboxItem item)
    {
        _outbox.Remove(item);
        _rows.Remove(item.EntityId);
        return Task.CompletedTask;
    }

    public Task UpdateOutboxAsync(OutboxItem item) => Task.CompletedTask;

    public Task<IReadOnlyList<Guid>> GetTracksWithPendingPointsAsync() =>
        Task.FromResult<IReadOnlyList<Guid>>(_points
            .Where(kv => kv.Value.Any(p => p.Sequence > _confirmed.GetValueOrDefault(kv.Key, -1)))
            .Select(kv => kv.Key).ToList());

    public Task<IReadOnlyList<TrackPoint>> GetUnconfirmedPointsAsync(Guid trackId, int max) =>
        Task.FromResult<IReadOnlyList<TrackPoint>>(_points[trackId]
            .Where(p => p.Sequence > _confirmed.GetValueOrDefault(trackId, -1))
            .OrderBy(p => p.Sequence).Take(max).ToList());

    public Task ConfirmPointsAsync(Guid trackId, int highestSequence)
    {
        _confirmed[trackId] = Math.Max(_confirmed.GetValueOrDefault(trackId, -1), highestSequence);
        return Task.CompletedTask;
    }

    public Task<long> GetCursorAsync() => Task.FromResult(_cursor);

    public Task SetCursorAsync(long sequence)
    {
        _cursor = sequence;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PendingUpload>> GetPendingUploadsAsync() =>
        Task.FromResult<IReadOnlyList<PendingUpload>>(All<Attachment>()
            .Where(a => _files.ContainsKey(a.Id) && !_uploaded.Contains(a.Id))
            .Select(a => new PendingUpload(a.Id, a.ContentType, a.Sha256)).ToList());

    public Task<Stream?> OpenAttachmentAsync(Guid attachmentId) =>
        Task.FromResult<Stream?>(_files.TryGetValue(attachmentId, out var d) ? new MemoryStream(d) : null);

    public Task MarkUploadedAsync(Guid attachmentId)
    {
        _uploaded.Add(attachmentId);
        return Task.CompletedTask;
    }
}
