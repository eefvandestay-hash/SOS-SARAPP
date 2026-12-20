using Spoor.App.Data;
using Spoor.Core.Domain;
using Spoor.Core.Geo;

namespace Spoor.App.Services;

/// <summary>
/// Te controleren punten (kleurtreffers uit Kleurscan) voor mijn team(s):
/// lijst met afstand/richting en de afhandeling (onderweg, niets gevonden, waarneming).
/// Alles lokaal opgeslagen en via de outbox gesynchroniseerd, dus ook offline bruikbaar.
/// </summary>
public sealed class CheckPointTasks(EntityStore store, AppSession session)
{
    public async Task<HashSet<Guid>> MyTeamsAsync(Guid operationId) =>
        (await store.ListAsync<TeamMembership>(operationId))
            .Where(m => m.MemberId == session.MemberId && m.LeftAt is null)
            .Select(m => m.TeamId)
            .ToHashSet();

    /// <summary>
    /// Punten voor mijn team(s); open punten zonder team alleen als <paramref name="includeUnassigned"/>.
    /// Nog te doen bovenaan (dichtstbij eerst), afgehandeld onderaan.
    /// </summary>
    public async Task<List<CheckPoint>> ForMeAsync(Guid operationId, GeoPosition? me, bool includeUnassigned = false)
    {
        var teams = await MyTeamsAsync(operationId);
        return (await store.ListAsync<CheckPoint>(operationId))
            .Where(c => c.Status != CheckPointStatus.Dismissed)
            .Where(c => c.AssignedTeamId is { } t ? teams.Contains(t) : includeUnassigned)
            .OrderBy(c => IsDone(c) ? 1 : 0)
            .ThenBy(c => me is { } p ? GeoMath.DistanceMeters(p, c.Position) : 0)
            .ThenBy(c => c.Code)
            .ToList();
    }

    public async Task<int> OpenCountAsync(Guid operationId)
    {
        var teams = await MyTeamsAsync(operationId);
        return (await store.ListAsync<CheckPoint>(operationId))
            .Count(c => c.AssignedTeamId is { } t && teams.Contains(t) && !IsDone(c) && c.Status != CheckPointStatus.Dismissed);
    }

    public static bool IsDone(CheckPoint c) => c.Status is CheckPointStatus.CheckedNothing or CheckPointStatus.CheckedClueFound;

    /// <summary>"340 m NO" vanaf mijn positie, of leeg zonder positie.</summary>
    public static string DistanceText(GeoPosition? me, GeoPosition target)
    {
        if (me is not { } p) return "";
        double d = GeoMath.DistanceMeters(p, target);
        string dist = d < 1000 ? $"{d:0} m" : $"{d / 1000:0.0} km".Replace('.', ',');
        return $"{dist} {ZoneQuery.CompassText(ZoneQuery.BearingDegrees(p, target))}";
    }

    public static string StatusText(CheckPointStatus s) => s switch
    {
        CheckPointStatus.Open => "Open",
        CheckPointStatus.Assigned => "Te controleren",
        CheckPointStatus.EnRoute => "Onderweg",
        CheckPointStatus.CheckedNothing => "Niets gevonden",
        CheckPointStatus.CheckedClueFound => "Waarneming gedaan",
        CheckPointStatus.Dismissed => "Vervallen",
        _ => s.ToString(),
    };

    public static string StatusColourHex(CheckPointStatus s) => s switch
    {
        CheckPointStatus.Open or CheckPointStatus.Assigned => "#F57C00",
        CheckPointStatus.EnRoute => "#1E88E5",
        CheckPointStatus.CheckedNothing => "#6B7280",
        CheckPointStatus.CheckedClueFound => "#C62828",
        _ => "#9CA3AF",
    };

    /// <summary>Status vastleggen. Teruggaan (bijv. van "niets gevonden" naar "onderweg") kan niet.</summary>
    public async Task<bool> SetStatusAsync(CheckPoint cp, CheckPointStatus status, string? notes = null, Guid? clueId = null)
    {
        if (StatusRules.Merge(cp.Status, status) != status) return false;

        var now = DateTimeOffset.UtcNow;
        cp.Status = status;
        if (status is CheckPointStatus.CheckedNothing or CheckPointStatus.CheckedClueFound)
        {
            cp.CheckedAt = now;
            cp.CheckedByMemberId = session.MemberId;
        }
        if (!string.IsNullOrWhiteSpace(notes)) cp.ResultNotes = notes.Trim();
        if (clueId is not null) cp.ResultClueId = clueId;
        cp.Touch(session.MemberId);
        await store.SaveAsync(cp);

        await store.SaveAsync(new LogEntry
        {
            OperationId = cp.OperationId,
            MemberId = session.MemberId,
            CreatedByMemberId = session.MemberId,
            CreatedOnDeviceId = session.DeviceId,
            Category = LogCategory.CheckPoint,
            Message = $"{cp.Code}: {StatusText(status).ToLowerInvariant()}" + (string.IsNullOrWhiteSpace(notes) ? "" : $" – {notes.Trim()}"),
            RelatedEntityType = nameof(CheckPoint),
            RelatedEntityId = cp.Id,
            Position = cp.Position,
            Timestamp = now,
        });
        return true;
    }
}
