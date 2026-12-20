using Spoor.Core.Common;
using Spoor.Core.Domain;
using Spoor.Core.Sync;
using Spoor.Server.Auth;
using Spoor.Server.Storage;

namespace Spoor.Server.Services;

/// <summary>
/// Verwerkt push en pull van toestellen en dashboard. De server is scheidsrechter:
/// conflicten lost <see cref="ConflictResolver"/> op, het resultaat gaat terug naar het toestel.
/// </summary>
public sealed class SyncService(ISyncStore store, TimeProvider time, ILogger<SyncService> logger)
{
    public const int MaxPullBatch = 500;

    public async Task<PushResponse> PushAsync(PushRequest request, Caller caller)
    {
        var results = new List<ChangeResult>();

        // Ouders vóór kinderen, ook als een toestel ze in een andere volgorde stuurt.
        var ordered = request.Changes
            .Select(c => (Change: c, Reg: TryGetRegistration(c.EntityType)))
            .OrderBy(x => x.Reg?.Order ?? int.MaxValue);

        foreach (var (change, reg) in ordered)
        {
            try
            {
                results.Add(reg is null
                    ? new ChangeResult(change.EntityId, ChangeResultStatus.Rejected, null, null, $"Onbekend type '{change.EntityType}'.")
                    : await ApplyChangeAsync(change, reg, caller));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Fout bij verwerken {Type} {Id}", change.EntityType, change.EntityId);
                results.Add(new ChangeResult(change.EntityId, ChangeResultStatus.RetryLater, null, null, "Serverfout"));
            }
        }

        var trackResults = new List<TrackBatchResult>();
        foreach (var batch in request.TrackPoints)
            trackResults.Add(await ApplyTrackPointsAsync(batch, caller));

        return new PushResponse(results, trackResults, time.GetUtcNow());
    }

    private async Task<ChangeResult> ApplyChangeAsync(ChangeEnvelope change, EntityRegistry.Registration reg, Caller caller)
    {
        if (SpoorJson.Deserialize(change.PayloadJson, reg.Type) is not Entity incoming || incoming.Id != change.EntityId)
            return Reject(change.EntityId, "Ongeldige inhoud.");

        if (change.Kind == ChangeKind.Delete) incoming.IsDeleted = true;

        var existingRow = await store.GetAsync(change.EntityId);
        Entity? existing = existingRow is null ? null : (Entity)SpoorJson.Deserialize(existingRow.Json, reg.Type);

        // ---- Rechten ----
        // Leden en toestellen hebben zelf geen actie-veld; ze horen bij de actie waarin ze zijn aangemeld.
        Guid? operationId = incoming is Member or Device
            ? existingRow?.OperationId ?? caller.OperationId
            : OperationIdOf(incoming);

        if (existingRow is not null)
        {
            if (existingRow.EntityType != reg.Name) return Reject(change.EntityId, "Id hoort bij een ander type.");
            if (existingRow.OperationId != operationId) return Reject(change.EntityId, "Record mag niet naar een andere actie.", existingRow);
        }

        switch (incoming)
        {
            case Device d when !caller.IsAdmin && d.Id != caller.DeviceId:
                return Reject(change.EntityId, "Alleen het eigen toestel.", existingRow);
            case Operation when !caller.IsAdmin:
                return Reject(change.EntityId, "Alleen de zoekleider.", existingRow);
            default:
                if (!caller.CanAccess(operationId)) return Reject(change.EntityId, "Geen toegang tot deze actie.", existingRow);
                break;
        }
        if (reg.IsSensitive && !caller.SeesSensitive)
            return Reject(change.EntityId, "Geen toegang tot persoonsgegevens.", existingRow);

        // ---- Conflict oplossen ----
        var (resolution, result, reason) =
            ConflictResolver.Resolve(reg.Type, existing, incoming, change.BaseRevision, caller.IsSearchManager);

        if (resolution == Resolution.KeepServer)
            return existingRow is null
                ? Reject(change.EntityId, reason ?? "Geweigerd.")
                : new ChangeResult(change.EntityId, ChangeResultStatus.Rejected, existingRow.Revision, existingRow.Sequence,
                    reason, existingRow.Json);

        long seq = await store.SaveAsync(result, operationId);
        return resolution == Resolution.Merged
            ? new ChangeResult(change.EntityId, ChangeResultStatus.Merged, result.Revision, seq, reason, SpoorJson.Serialize<object>(result))
            : new ChangeResult(change.EntityId, ChangeResultStatus.Accepted, result.Revision, seq);
    }

    private async Task<TrackBatchResult> ApplyTrackPointsAsync(TrackPointBatch batch, Caller caller)
    {
        var trackRow = await store.GetAsync(batch.TrackId);
        if (trackRow is null || trackRow.OperationId is not { } op || !caller.CanAccess(op))
        {
            // Track nog onbekend (komt bij een volgende push): niets bevestigen.
            var known = await store.GetTrackPointsAsync(batch.TrackId);
            return new TrackBatchResult(batch.TrackId, known.Count == 0 ? -1 : known[^1].Sequence);
        }

        var valid = batch.Points
            .Where(p => p.TrackId == batch.TrackId && p.Latitude is >= -90 and <= 90 && p.Longitude is >= -180 and <= 180)
            .ToList();
        int highest = await store.AppendTrackPointsAsync(batch.TrackId, op, valid);
        return new TrackBatchResult(batch.TrackId, highest);
    }

    public async Task<PullResponse> PullAsync(PullRequest request, Caller caller)
    {
        // Een zoeker haalt alleen zijn eigen actie op, wat hij ook vraagt.
        Guid? operationId = caller.IsAdmin ? request.OperationIds.FirstOrDefault() : caller.OperationId;
        if (operationId is not { } op || op == Guid.Empty)
            return new PullResponse([], request.SinceSequence, false, time.GetUtcNow());

        int max = Math.Clamp(request.MaxChanges, 1, MaxPullBatch);
        var rows = await store.ChangesSinceAsync(request.SinceSequence, op, max + 1);
        bool hasMore = rows.Count > max;
        var page = rows.Take(max).ToList();

        var changes = page
            .Where(r => caller.SeesSensitive || !EntityRegistry.Get(r.EntityType).IsSensitive)
            .Select(r => new ServerChange(r.EntityType, r.Id, r.Sequence, r.Revision, r.IsDeleted, r.Json))
            .ToList();

        long next = page.Count > 0 ? page[^1].Sequence : request.SinceSequence;
        return new PullResponse(changes, next, hasMore, time.GetUtcNow());
    }

    /// <summary>Bij welke actie een record hoort. Een zoekactie hoort bij zichzelf.</summary>
    public static Guid? OperationIdOf(Entity e) => e switch
    {
        OperationEntity oe => oe.OperationId,
        Operation o => o.Id,
        _ => null,
    };

    private static EntityRegistry.Registration? TryGetRegistration(string name)
    {
        try { return EntityRegistry.Get(name); }
        catch (KeyNotFoundException) { return null; }
    }

    private static ChangeResult Reject(Guid id, string reason, StoredEntity? current = null) =>
        new(id, ChangeResultStatus.Rejected, current?.Revision, current?.Sequence, reason, current?.Json);
}
