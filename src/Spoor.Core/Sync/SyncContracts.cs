using Spoor.Core.Domain;

namespace Spoor.Core.Sync;

public enum ChangeKind { Upsert, Delete }

/// <summary>Eén lokale wijziging die naar de server gaat.</summary>
/// <param name="BaseRevision">Revisie waarop het toestel de wijziging baseerde (0 = nieuw record).</param>
public sealed record ChangeEnvelope(
    string EntityType,
    Guid EntityId,
    Guid? OperationId,
    int BaseRevision,
    ChangeKind Kind,
    string PayloadJson,
    DateTimeOffset ClientUpdatedAt);

/// <summary>GPS-punten van één track; mag dubbel verstuurd worden (server negeert bekende Sequence).</summary>
public sealed record TrackPointBatch(Guid TrackId, IReadOnlyList<TrackPoint> Points);

public sealed record PushRequest(
    Guid DeviceId,
    Guid MemberId,
    string AppVersion,
    IReadOnlyList<ChangeEnvelope> Changes,
    IReadOnlyList<TrackPointBatch> TrackPoints);

public enum ChangeResultStatus
{
    /// <summary>Opgeslagen zoals verstuurd.</summary>
    Accepted,
    /// <summary>Conflict opgelost door samenvoegen; toestel moet <see cref="ChangeResult.ServerPayloadJson"/> overnemen.</summary>
    Merged,
    /// <summary>Niet toegestaan (rechten of beleid); toestel neemt de serverversie over.</summary>
    Rejected,
    /// <summary>Tijdelijke fout; later opnieuw proberen.</summary>
    RetryLater,
}

public sealed record ChangeResult(
    Guid EntityId,
    ChangeResultStatus Status,
    int? ServerRevision,
    long? ServerSequence,
    string? Reason = null,
    string? ServerPayloadJson = null);

/// <param name="HighestStoredSequence">Hoogste opgeslagen punt; toestel mag alles t/m dit nummer als verstuurd markeren.</param>
public sealed record TrackBatchResult(Guid TrackId, int HighestStoredSequence);

public sealed record PushResponse(
    IReadOnlyList<ChangeResult> Results,
    IReadOnlyList<TrackBatchResult> TrackResults,
    DateTimeOffset ServerTime);

public sealed record PullRequest(
    Guid DeviceId,
    long SinceSequence,
    IReadOnlyList<Guid> OperationIds,
    int MaxChanges = 500);

public sealed record ServerChange(
    string EntityType,
    Guid EntityId,
    long ServerSequence,
    int Revision,
    bool IsDeleted,
    string PayloadJson);

public sealed record PullResponse(
    IReadOnlyList<ServerChange> Changes,
    long NextSequence,
    bool HasMore,
    DateTimeOffset ServerTime);
