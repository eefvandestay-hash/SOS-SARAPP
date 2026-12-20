using System.Security.Cryptography;
using Spoor.Core.Common;
using Spoor.Core.Domain;
using Spoor.Core.Geo;
using Spoor.Core.Sync;
using Spoor.Server.Auth;
using Spoor.Server.Storage;

namespace Spoor.Server.Services;

/// <summary>Zoekacties aanmaken, aanmelden met code en het overzicht voor de commandopost.</summary>
public sealed class OperationService(ISyncStore store, TokenService tokens, TimeProvider time)
{
    private const int MaxTrackPointsInOverview = 600;

    // ---------- Acties ----------

    public async Task<IReadOnlyList<OperationSummary>> ListAsync()
    {
        var ops = (await store.ListAllOfTypeAsync(nameof(Operation)))
            .Select(r => SpoorJson.Deserialize<Operation>(r.Json))
            .Where(o => !o.IsDeleted)
            .OrderByDescending(o => o.CreatedAt)
            .ToList();

        var list = new List<OperationSummary>();
        foreach (var o in ops)
        {
            int members = (await store.ListAsync(nameof(Member), o.Id)).Count;
            int clues = (await store.ListAsync(nameof(Clue), o.Id)).Count(r => !r.IsDeleted);
            list.Add(new OperationSummary(o.Id, o.Code, o.Name, o.Status, await store.GetJoinCodeAsync(o.Id), o.CreatedAt, members, clues));
        }
        return list;
    }

    public async Task<Operation> CreateAsync(CreateOperationRequest request)
    {
        var now = time.GetUtcNow();
        int count = (await store.ListAllOfTypeAsync(nameof(Operation))).Count;
        var op = new Operation
        {
            Code = string.IsNullOrWhiteSpace(request.Code) ? $"{now:yyyy}-{count + 1:000}" : request.Code.Trim(),
            Name = string.IsNullOrWhiteSpace(request.Name) ? "Zoekactie" : request.Name.Trim(),
            Status = OperationStatus.Active,
            StartedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await store.SaveAsync(op, op.Id);
        await store.SetJoinCodeAsync(op.Id, await NewJoinCodeAsync());

        if (request.WithDemoData) await AddDemoDataAsync(op);
        return op;
    }

    public async Task<string> RotateJoinCodeAsync(Guid operationId)
    {
        string code = await NewJoinCodeAsync();
        await store.SetJoinCodeAsync(operationId, code);
        return code;
    }

    private async Task<string> NewJoinCodeAsync()
    {
        for (int i = 0; i < 50; i++)
        {
            string code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("000000");
            if (await store.FindOperationByJoinCodeAsync(code) is null) return code;
        }
        throw new InvalidOperationException("Geen vrije aanmeldcode gevonden.");
    }

    // ---------- Aanmelden ----------

    public async Task<JoinResponse?> JoinAsync(JoinRequest request)
    {
        string code = new(request.Code.Where(char.IsDigit).ToArray());
        if (code.Length != 6 || string.IsNullOrWhiteSpace(request.DisplayName) || request.DeviceId == Guid.Empty) return null;

        if (await store.FindOperationByJoinCodeAsync(code) is not { } opId) return null;
        var opRow = await store.GetAsync(opId);
        if (opRow is null) return null;
        var op = SpoorJson.Deserialize<Operation>(opRow.Json);
        if (op.Status is OperationStatus.Completed or OperationStatus.Cancelled || op.IsDeleted) return null;

        var now = time.GetUtcNow();

        // Zelfde toestel opnieuw aangemeld: zelfde lid (zo blijven tracks en meldingen bij elkaar).
        var member = (await store.ListAsync(nameof(Member), opId))
            .Select(r => SpoorJson.Deserialize<Member>(r.Json))
            .FirstOrDefault(m => m.CreatedOnDeviceId == request.DeviceId && !m.IsDeleted);

        if (member is null)
        {
            member = new Member
            {
                DisplayName = request.DisplayName.Trim(),
                Callsign = string.IsNullOrWhiteSpace(request.Callsign) ? null : request.Callsign.Trim(),
                Roles = MemberRole.Searcher,
                CreatedOnDeviceId = request.DeviceId,
                CreatedAt = now,
                UpdatedAt = now,
            };
        }
        else
        {
            member.DisplayName = request.DisplayName.Trim();
            member.Callsign = string.IsNullOrWhiteSpace(request.Callsign) ? member.Callsign : request.Callsign.Trim();
            member.Touch(member.Id, now);
        }
        member.CreatedByMemberId = member.Id;
        await store.SaveAsync(member, opId);

        var device = new Device
        {
            Id = request.DeviceId,
            MemberId = member.Id,
            Platform = Enum.TryParse<DevicePlatform>(request.Platform, true, out var p) ? p : DevicePlatform.Android,
            AppVersion = request.AppVersion,
            LastSyncAt = now,
            CreatedAt = now,
            UpdatedAt = now,
            CreatedByMemberId = member.Id,
            CreatedOnDeviceId = request.DeviceId,
        };
        var existingDevice = await store.GetAsync(request.DeviceId);
        if (existingDevice is not null) device.Revision = existingDevice.Revision + 1;
        await store.SaveAsync(device, opId);

        await EnsureInTeamAsync(opId, member.Id, now);

        await store.SaveAsync(new LogEntry
        {
            OperationId = opId,
            MemberId = member.Id,
            Category = LogCategory.Operation,
            Message = $"{member.DisplayName} aangemeld ({device.Platform}, app {request.AppVersion})",
            CreatedAt = now,
            UpdatedAt = now,
            Timestamp = now,
        }, opId);

        string token = await tokens.IssueAsync(
            new Caller(member.Id, request.DeviceId, opId, member.Roles), TokenService.FieldTokenLifetime);
        return new JoinResponse(token, member.Id, opId, op.Code, op.Name, member.Roles);
    }

    /// <summary>
    /// Nieuw lid zonder team komt in het team met de minste leden. De zoekleider kan dat later aanpassen.
    /// Zo ziet een zoeker direct de opdrachten van zijn team.
    /// </summary>
    private async Task EnsureInTeamAsync(Guid opId, Guid memberId, DateTimeOffset now)
    {
        var teams = (await store.ListAsync(nameof(Team), opId))
            .Select(r => SpoorJson.Deserialize<Team>(r.Json))
            .Where(t => !t.IsDeleted && !t.IsDisbanded)
            .ToList();
        if (teams.Count == 0) return;

        var memberships = (await store.ListAsync(nameof(TeamMembership), opId))
            .Select(r => SpoorJson.Deserialize<TeamMembership>(r.Json))
            .Where(m => !m.IsDeleted && m.LeftAt is null)
            .ToList();
        if (memberships.Any(m => m.MemberId == memberId)) return;

        var team = teams.OrderBy(t => memberships.Count(m => m.TeamId == t.Id)).ThenBy(t => t.Callsign).First();
        await store.SaveAsync(new TeamMembership
        {
            OperationId = opId,
            TeamId = team.Id,
            MemberId = memberId,
            JoinedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        }, opId);
    }

    // ---------- Overzicht commandopost ----------

    public async Task<OperationOverview?> OverviewAsync(Guid opId)
    {
        var opRow = await store.GetAsync(opId);
        if (opRow is null) return null;

        async Task<List<T>> All<T>() where T : Entity =>
            (await store.ListAsync(typeof(T).Name, opId))
                .Where(r => !r.IsDeleted)
                .Select(r => SpoorJson.Deserialize<T>(r.Json))
                .ToList();

        var members = await All<Member>();
        var memberships = await All<TeamMembership>();
        var tracks = await All<Track>();
        var trackById = tracks.ToDictionary(t => t.Id);

        // Laatste positie per lid
        var latest = await store.LatestPointsAsync(opId);
        var positions = latest
            .Where(p => trackById.ContainsKey(p.TrackId))
            .GroupBy(p => trackById[p.TrackId].MemberId)
            .Select(g => g.OrderByDescending(p => p.Point.Timestamp).First())
            .Select(p =>
            {
                var track = trackById[p.TrackId];
                var m = members.FirstOrDefault(x => x.Id == track.MemberId);
                return new LivePosition(track.MemberId, m?.DisplayName ?? "?", m?.Callsign, track.TeamId, track.AssignmentId,
                    p.Point.Latitude, p.Point.Longitude, p.Point.AccuracyMeters, p.Point.Timestamp);
            })
            .ToList();

        var trackOverviews = new List<TrackOverview>();
        foreach (var t in tracks)
        {
            var pts = await store.GetTrackPointsAsync(t.Id);
            int step = Math.Max(1, (int)Math.Ceiling(pts.Count / (double)MaxTrackPointsInOverview));
            var simplified = pts.Where((_, i) => i % step == 0 || i == pts.Count - 1)
                .Select(p => new[] { Math.Round(p.Latitude, 6), Math.Round(p.Longitude, 6) })
                .ToList();
            double length = t.LengthMeters > 0 ? t.LengthMeters : GeoMath.PathLengthMeters(pts.Select(p => p.ToPosition()).ToList());
            trackOverviews.Add(new TrackOverview(t.Id, t.MemberId, t.TeamId, t.AssignmentId, t.StartedAt, t.EndedAt, length, simplified));
        }

        var log = (await All<LogEntry>()).OrderByDescending(l => l.Timestamp).Take(200).ToList();

        return new OperationOverview(
            SpoorJson.Deserialize<Operation>(opRow.Json),
            await store.GetJoinCodeAsync(opId),
            members,
            await All<Team>(),
            memberships,
            await All<Segment>(),
            await All<Assignment>(),
            await All<Clue>(),
            await All<CheckPoint>(),
            await All<Attachment>(),
            await All<KeyLocation>(),
            positions,
            trackOverviews,
            log,
            time.GetUtcNow());
    }

    // ---------- Demo ----------

    private async Task AddDemoDataAsync(Operation op)
    {
        var now = time.GetUtcNow();
        T Stamp<T>(T e) where T : Entity { e.CreatedAt = now; e.UpdatedAt = now; return e; }

        await store.SaveAsync(Stamp(new KeyLocation
        {
            OperationId = op.Id, Type = KeyLocationType.CommandPost, Label = "Commandopost", Position = new(52.2235, 5.8495),
        }), op.Id);

        var bravo = Stamp(new Team { OperationId = op.Id, Callsign = "Team Bravo", ColourHex = "#1E88E5" });
        var alpha = Stamp(new Team { OperationId = op.Id, Callsign = "Team Alpha", ColourHex = "#8E24AA" });
        await store.SaveAsync(bravo, op.Id);
        await store.SaveAsync(alpha, op.Id);

        var a1 = Square(op.Id, "A1", 52.2250, 5.8500, 300, TerrainType.Forest, 0.30, 1);
        var a2 = Square(op.Id, "A2", 52.2250, 5.8545, 300, TerrainType.Heath, 0.20, 2);
        var b1 = Square(op.Id, "B1", 52.2220, 5.8500, 250, TerrainType.Mixed, 0.25, 1);
        var b2 = Square(op.Id, "B2", 52.2220, 5.8540, 250, TerrainType.OpenField, 0.25, 2);
        foreach (var s in new[] { a1, a2, b1, b2 }) await store.SaveAsync(Stamp(s), op.Id);

        (string Code, Segment Seg, Team Team, SearchMethod Method, double Spacing, string Text)[] opds =
        [
            ("OPD-01", a1, bravo, SearchMethod.LineSearch, 10.0, "Linie noord → zuid, start bij de slagboom. Let op de greppel aan de oostkant."),
            ("OPD-02", b1, bravo, SearchMethod.Hasty, 25.0, "Snelle ronde langs paden en bankjes. Roepen en luisteren bij elk kruispunt."),
            ("OPD-03", a2, alpha, SearchMethod.LineSearch, 15.0, "Heide in linie, oost → west."),
            ("OPD-04", b2, alpha, SearchMethod.Perimeter, 20.0, "Randen van het weiland en de sloot aflopen."),
        ];
        foreach (var o in opds)
        {
            await store.SaveAsync(Stamp(new Assignment
            {
                OperationId = op.Id, Code = o.Code, SegmentId = o.Seg.Id, TeamId = o.Team.Id, Method = o.Method,
                PlannedSpacingMeters = o.Spacing, Status = AssignmentStatus.Issued, IssuedAt = now, Instructions = o.Text,
            }), op.Id);
        }
    }

    private static Segment Square(Guid opId, string code, double lat, double lon, double size, TerrainType terrain, double poa, int prio)
    {
        double dLat = size / 111_195.0;
        double dLon = size / (111_195.0 * Math.Cos(lat * Math.PI / 180));
        return new Segment
        {
            OperationId = opId, Code = code, Terrain = terrain, ProbabilityOfArea = poa, Priority = prio, Status = SegmentStatus.Assigned,
            Boundary = [new GeoPosition(lat, lon), new(lat, lon + dLon), new(lat - dLat, lon + dLon), new(lat - dLat, lon)],
        };
    }
}
