using Spoor.Core.Common;
using Spoor.Core.Domain;

namespace Spoor.Server.Storage;

/// <summary>Opgeslagen entiteit zoals de server hem bewaart (JSON + zoekvelden).</summary>
public sealed record StoredEntity(
    string EntityType,
    Guid Id,
    Guid? OperationId,
    int Revision,
    long Sequence,
    bool IsDeleted,
    string Json);

public sealed record TokenRecord(
    string Hash,
    Guid? MemberId,
    Guid? DeviceId,
    Guid? OperationId,
    MemberRole Roles,
    DateTimeOffset ExpiresAt);

public sealed record StoredPoint(Guid TrackId, TrackPoint Point);

/// <summary>
/// Opslag van de server. Eén oplopend volgnummer over alle wijzigingen: toestellen halen
/// "alles na volgnummer X" op. Implementaties: SQLite (productie) en geheugen (tests).
/// </summary>
public interface ISyncStore
{
    Task<StoredEntity?> GetAsync(Guid id);

    /// <summary>
    /// Sla op en ken een nieuw volgnummer toe (wordt ook in <see cref="Entity.ServerSequence"/> gezet).
    /// <paramref name="operationId"/> bepaalt bij welke actie het record hoort (voor ophalen).
    /// </summary>
    Task<long> SaveAsync(Entity entity, Guid? operationId);

    Task<IReadOnlyList<StoredEntity>> ChangesSinceAsync(long sinceSequence, Guid operationId, int max);

    Task<IReadOnlyList<StoredEntity>> ListAsync(string entityType, Guid operationId);

    Task<IReadOnlyList<StoredEntity>> ListAllOfTypeAsync(string entityType);

    /// <summary>Voeg punten toe (dubbele worden genegeerd). Geeft het hoogste opgeslagen volgnummer van de track.</summary>
    Task<int> AppendTrackPointsAsync(Guid trackId, Guid operationId, IReadOnlyList<TrackPoint> points);

    Task<IReadOnlyList<TrackPoint>> GetTrackPointsAsync(Guid trackId);

    /// <summary>Laatste punt per track binnen een actie.</summary>
    Task<IReadOnlyList<StoredPoint>> LatestPointsAsync(Guid operationId);

    Task SaveTokenAsync(TokenRecord token);
    Task<TokenRecord?> FindTokenAsync(string hash);

    Task SetJoinCodeAsync(Guid operationId, string code);
    Task<Guid?> FindOperationByJoinCodeAsync(string code);
    Task<string?> GetJoinCodeAsync(Guid operationId);
}
