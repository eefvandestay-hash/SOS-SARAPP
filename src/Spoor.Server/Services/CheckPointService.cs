using Spoor.Core.Common;
using Spoor.Core.Domain;
using Spoor.Core.Geo;
using Spoor.Core.Sync;
using Spoor.Server.Storage;

namespace Spoor.Server.Services;

/// <summary>
/// Te controleren punten (kleurtreffers uit Kleurscan e.d.) aanmaken en automatisch aan een team geven:
/// 1. het team dat nu in de sector zoekt waar het punt in ligt;
/// 2. anders het team met de dichtstbijzijnde zoeker (laatste positie, max. 5 km);
/// 3. anders blijft het punt open voor de zoekleider.
/// </summary>
public sealed class CheckPointService(ISyncStore store, TimeProvider time)
{
    /// <summary>Een treffer binnen deze afstand van een open punt met dezelfde kleur is een dubbele.</summary>
    public const double DuplicateMeters = 10;
    public const double MaxAutoAssignMeters = 5000;

    public async Task<CheckPointImportResult> CreateAsync(Guid opId, IReadOnlyList<CheckPointInput> inputs, string source)
    {
        var now = time.GetUtcNow();
        async Task<List<T>> All<T>() where T : Entity =>
            (await store.ListAsync(typeof(T).Name, opId)).Where(r => !r.IsDeleted).Select(r => SpoorJson.Deserialize<T>(r.Json)).ToList();

        var existing = await All<CheckPoint>();
        var segments = await All<Segment>();
        var assignments = await All<Assignment>();
        var tracks = (await All<Track>()).ToDictionary(t => t.Id);
        var teams = (await All<Team>()).Where(t => !t.IsDisbanded).ToDictionary(t => t.Id);
        var latest = await store.LatestPointsAsync(opId);

        // Laatste positie per team (dichtstbijzijnde zoeker telt).
        var teamPositions = latest
            .Where(p => tracks.TryGetValue(p.TrackId, out var t) && t.TeamId is { } tid && teams.ContainsKey(tid)
                        && now - p.Point.Timestamp < TimeSpan.FromMinutes(30))
            .Select(p => (TeamId: tracks[p.TrackId].TeamId!.Value, Position: p.Point.ToPosition()))
            .ToList();

        int next = existing.Count + 1, created = 0, skipped = 0, assigned = 0;
        var codes = new List<string>();

        foreach (var input in inputs)
        {
            var pos = new GeoPosition(input.Latitude, input.Longitude);
            if (!pos.IsValid) { skipped++; continue; }

            bool duplicate = existing.Any(c => c.Status is not CheckPointStatus.Dismissed
                && string.Equals(c.MatchedColourHex, input.ColourHex, StringComparison.OrdinalIgnoreCase)
                && GeoMath.DistanceMeters(c.Position, pos) < DuplicateMeters);
            if (duplicate) { skipped++; continue; }

            Guid? teamId = TeamFor(pos, segments, assignments, teamPositions);
            var cp = new CheckPoint
            {
                OperationId = opId,
                Code = $"K-{next++:000}",
                Source = CheckPointSource.ColourScan,
                Position = pos,
                Description = string.Join(" · ", new[] { input.Name, input.Description }.Where(s => !string.IsNullOrWhiteSpace(s))),
                MatchedColourHex = input.ColourHex,
                MatchScore = input.Score,
                SourceImageReference = input.ImageReference,
                AssignedTeamId = teamId,
                Status = teamId is null ? CheckPointStatus.Open : CheckPointStatus.Assigned,
                CreatedAt = now,
                UpdatedAt = now,
            };
            if (string.IsNullOrWhiteSpace(cp.Description)) cp.Description = null;
            await store.SaveAsync(cp, opId);
            existing.Add(cp);
            codes.Add(cp.Code);
            created++;
            if (teamId is not null) assigned++;
        }

        if (created > 0)
        {
            await store.SaveAsync(new LogEntry
            {
                OperationId = opId,
                Category = LogCategory.CheckPoint,
                Message = $"{source}: {created} te controleren punt(en) toegevoegd ({assigned} direct aan een team gegeven)"
                          + (skipped > 0 ? $", {skipped} dubbel/ongeldig overgeslagen" : ""),
                Timestamp = now,
                CreatedAt = now,
                UpdatedAt = now,
            }, opId);
        }
        return new CheckPointImportResult(created, skipped, assigned, codes);
    }

    private static Guid? TeamFor(GeoPosition pos, List<Segment> segments, List<Assignment> assignments,
        List<(Guid TeamId, GeoPosition Position)> teamPositions)
    {
        // 1. Team dat nu in deze sector zoekt (of de opdracht al heeft).
        var segment = segments.FirstOrDefault(s => s.Boundary.Count >= 3 && GeoMath.Contains(s.Boundary, pos));
        if (segment is not null)
        {
            var active = assignments
                .Where(a => a.SegmentId == segment.Id && a.Status is AssignmentStatus.InProgress or AssignmentStatus.Accepted or AssignmentStatus.Issued)
                .OrderBy(a => a.Status == AssignmentStatus.InProgress ? 0 : 1)
                .FirstOrDefault();
            if (active is not null) return active.TeamId;
        }

        // 2. Dichtstbijzijnde zoeker.
        var nearest = teamPositions
            .Select(t => (t.TeamId, Distance: GeoMath.DistanceMeters(t.Position, pos)))
            .Where(t => t.Distance <= MaxAutoAssignMeters)
            .OrderBy(t => t.Distance)
            .FirstOrDefault();
        return nearest.Distance > 0 || nearest.TeamId != Guid.Empty ? nearest.TeamId : null;
    }
}
