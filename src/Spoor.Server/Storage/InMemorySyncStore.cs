using Spoor.Core.Common;
using Spoor.Core.Domain;
using Spoor.Core.Sync;

namespace Spoor.Server.Storage;

/// <summary>Opslag in het geheugen: voor tests en snel uitproberen. Alles weg bij herstart.</summary>
public sealed class InMemorySyncStore : ISyncStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, StoredEntity> _entities = [];
    private readonly SortedDictionary<long, Guid> _bySequence = [];
    private readonly Dictionary<Guid, SortedDictionary<int, TrackPoint>> _points = [];
    private readonly Dictionary<Guid, Guid> _trackOperation = [];
    private readonly Dictionary<string, TokenRecord> _tokens = [];
    private readonly Dictionary<Guid, string> _joinCodes = [];
    private long _sequence;

    public Task<StoredEntity?> GetAsync(Guid id)
    {
        lock (_lock) return Task.FromResult(_entities.GetValueOrDefault(id));
    }

    public Task<long> SaveAsync(Entity entity, Guid? operationId)
    {
        lock (_lock)
        {
            long seq = ++_sequence;
            entity.ServerSequence = seq;
            var type = EntityRegistry.Get(entity.GetType()).Name;
            if (_entities.TryGetValue(entity.Id, out var old)) _bySequence.Remove(old.Sequence);
            _entities[entity.Id] = new StoredEntity(type, entity.Id, operationId, entity.Revision, seq, entity.IsDeleted,
                SpoorJson.Serialize<object>(entity));
            _bySequence[seq] = entity.Id;
            return Task.FromResult(seq);
        }
    }

    public Task<IReadOnlyList<StoredEntity>> ChangesSinceAsync(long sinceSequence, Guid operationId, int max)
    {
        lock (_lock)
        {
            var list = _bySequence.Where(kv => kv.Key > sinceSequence)
                .Select(kv => _entities[kv.Value])
                .Where(e => e.OperationId == operationId)
                .Take(max)
                .ToList();
            return Task.FromResult<IReadOnlyList<StoredEntity>>(list);
        }
    }

    public Task<IReadOnlyList<StoredEntity>> ListAsync(string entityType, Guid operationId)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<StoredEntity>>(_entities.Values
                .Where(e => e.EntityType == entityType && e.OperationId == operationId).ToList());
    }

    public Task<IReadOnlyList<StoredEntity>> ListAllOfTypeAsync(string entityType)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<StoredEntity>>(_entities.Values.Where(e => e.EntityType == entityType).ToList());
    }

    public Task<int> AppendTrackPointsAsync(Guid trackId, Guid operationId, IReadOnlyList<TrackPoint> points)
    {
        lock (_lock)
        {
            if (!_points.TryGetValue(trackId, out var dict)) _points[trackId] = dict = [];
            _trackOperation[trackId] = operationId;
            foreach (var p in points) dict.TryAdd(p.Sequence, p);
            return Task.FromResult(dict.Count == 0 ? -1 : dict.Keys.Max());
        }
    }

    public Task<IReadOnlyList<TrackPoint>> GetTrackPointsAsync(Guid trackId)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<TrackPoint>>(_points.TryGetValue(trackId, out var d) ? d.Values.ToList() : []);
    }

    public Task<IReadOnlyList<StoredPoint>> LatestPointsAsync(Guid operationId)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<StoredPoint>>(_trackOperation
                .Where(kv => kv.Value == operationId && _points[kv.Key].Count > 0)
                .Select(kv => new StoredPoint(kv.Key, _points[kv.Key].Values.Last()))
                .ToList());
    }

    public Task SaveTokenAsync(TokenRecord token)
    {
        lock (_lock) _tokens[token.Hash] = token;
        return Task.CompletedTask;
    }

    public Task<TokenRecord?> FindTokenAsync(string hash)
    {
        lock (_lock) return Task.FromResult(_tokens.GetValueOrDefault(hash));
    }

    public Task SetJoinCodeAsync(Guid operationId, string code)
    {
        lock (_lock) _joinCodes[operationId] = code;
        return Task.CompletedTask;
    }

    public Task<Guid?> FindOperationByJoinCodeAsync(string code)
    {
        lock (_lock)
        {
            foreach (var kv in _joinCodes)
                if (kv.Value == code) return Task.FromResult<Guid?>(kv.Key);
            return Task.FromResult<Guid?>(null);
        }
    }

    public Task<string?> GetJoinCodeAsync(Guid operationId)
    {
        lock (_lock) return Task.FromResult(_joinCodes.GetValueOrDefault(operationId));
    }
}
