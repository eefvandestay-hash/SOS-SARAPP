using Spoor.Core.Common;
using Spoor.Core.Sync;

namespace Spoor.App.Data;

/// <summary>
/// Lokale opslag van domeinobjecten. Elke wijziging komt in dezelfde transactie in de
/// sync-wachtrij, zodat er bij crash of lege accu nooit iets verloren gaat.
/// </summary>
public sealed class EntityStore(LocalDatabase database)
{
    /// <summary>Na elke lokale wijziging: de sync kan dan snel versturen.</summary>
    public event EventHandler? LocalChange;

    public async Task<T?> GetAsync<T>(Guid id) where T : Entity
    {
        var db = await database.GetAsync();
        var row = await db.FindAsync<EntityRow>(id);
        return row is null || row.IsDeleted ? null : SpoorJson.Deserialize<T>(row.Json);
    }

    public async Task<List<T>> ListAsync<T>(Guid? operationId = null) where T : Entity
    {
        var db = await database.GetAsync();
        string type = EntityRegistry.Get(typeof(T)).Name;

        var query = db.Table<EntityRow>().Where(r => r.EntityType == type && !r.IsDeleted);
        if (operationId is { } op) query = query.Where(r => r.OperationId == op);

        var rows = await query.ToListAsync();
        return rows.Select(r => SpoorJson.Deserialize<T>(r.Json)).ToList();
    }

    /// <summary>
    /// Sla een lokale wijziging op en zet hem in de wachtrij.
    /// Roep bij een bestaand object eerst <see cref="Entity.Touch"/> aan.
    /// </summary>
    public async Task SaveAsync<T>(T entity) where T : Entity
    {
        var db = await database.GetAsync();
        var reg = EntityRegistry.Get(typeof(T));
        string json = SpoorJson.Serialize(entity);
        Guid? operationId = (entity as OperationEntity)?.OperationId;
        long now = Ticks.From(DateTimeOffset.UtcNow);

        await db.RunInTransactionAsync(conn =>
        {
            var existing = conn.Find<EntityRow>(entity.Id);
            int serverRevision = existing?.ServerRevision ?? 0;

            conn.InsertOrReplace(new EntityRow
            {
                Id = entity.Id,
                EntityType = reg.Name,
                OperationId = operationId,
                Revision = entity.Revision,
                ServerRevision = serverRevision,
                ServerSequence = existing?.ServerSequence,
                UpdatedAtTicks = Ticks.From(entity.UpdatedAt),
                IsDeleted = entity.IsDeleted,
                Json = json,
            });

            var kind = entity.IsDeleted ? ChangeKind.Delete : ChangeKind.Upsert;
            Guid id = entity.Id;
            var pending = conn.Table<OutboxRow>().Where(o => o.EntityId == id).FirstOrDefault();

            if (pending is not null)
            {
                // Nog niet verstuurd: samenvoegen (nieuwste inhoud, oorspronkelijke BaseRevision).
                pending.Kind = (int)kind;
                pending.PayloadJson = json;
                pending.ClientUpdatedAtTicks = Ticks.From(entity.UpdatedAt);
                pending.Attempts = 0;
                pending.NextAttemptAtTicks = 0;
                pending.LastError = null;
                conn.Update(pending);
            }
            else
            {
                conn.Insert(new OutboxRow
                {
                    EntityType = reg.Name,
                    EntityId = entity.Id,
                    OperationId = operationId,
                    Kind = (int)kind,
                    BaseRevision = serverRevision,
                    PayloadJson = json,
                    SyncOrder = reg.Order,
                    CreatedAtTicks = now,
                    ClientUpdatedAtTicks = Ticks.From(entity.UpdatedAt),
                });
            }
        });
        LocalChange?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Sla een object op dat van de server komt (of demodata): niet in de wachtrij.
    /// </summary>
    public async Task SaveFromServerAsync<T>(T entity, long? serverSequence = null) where T : Entity
    {
        var db = await database.GetAsync();
        await db.InsertOrReplaceAsync(new EntityRow
        {
            Id = entity.Id,
            EntityType = EntityRegistry.Get(typeof(T)).Name,
            OperationId = (entity as OperationEntity)?.OperationId,
            Revision = entity.Revision,
            ServerRevision = entity.Revision,
            ServerSequence = serverSequence,
            UpdatedAtTicks = Ticks.From(entity.UpdatedAt),
            IsDeleted = entity.IsDeleted,
            Json = SpoorJson.Serialize(entity),
        });
    }

    public async Task<int> CountPendingAsync()
    {
        var db = await database.GetAsync();
        return await db.Table<OutboxRow>().CountAsync();
    }
}
