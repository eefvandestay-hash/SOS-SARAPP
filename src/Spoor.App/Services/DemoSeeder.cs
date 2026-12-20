using Spoor.App.Data;
using Spoor.Core.Domain;
using Spoor.Core.Geo;

namespace Spoor.App.Services;

/// <summary>
/// Vult een lege database met een oefenactie op de Veluwe, zodat de app zonder backend
/// te testen is. Verdwijnt zodra de echte sync er is.
/// </summary>
public sealed class DemoSeeder(EntityStore store, AppSession session)
{
    private const string DemoOperationKey = "spoor.demo_operation_id";

    public async Task EnsureSeededAsync()
    {
        if (Guid.TryParse(Preferences.Default.Get(DemoOperationKey, ""), out var demoId)
            && await store.GetAsync<Operation>(demoId) is not null)
        {
            session.ActiveOperationId = demoId;
            session.OperationTitle = "2026-DEMO · Oefening Hoog Soeren";
            return;
        }

        var me = new Member { DisplayName = "Demo zoeker", Callsign = "Bravo-2", Roles = MemberRole.Searcher | MemberRole.TeamLeader };
        session.MemberId = me.Id;

        var op = new Operation
        {
            Code = "2026-DEMO",
            Name = "Oefening Hoog Soeren",
            Status = OperationStatus.Active,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-30),
            DefaultSpacingMeters = 10,
        };

        var cp = new KeyLocation
        {
            OperationId = op.Id, Type = KeyLocationType.CommandPost, Label = "Commandopost",
            Position = new(52.2235, 5.8495),
        };

        var team = new Team { OperationId = op.Id, Callsign = "Team Bravo", LeaderMemberId = me.Id, ColourHex = "#1E88E5" };
        var membership = new TeamMembership { OperationId = op.Id, TeamId = team.Id, MemberId = me.Id };

        var a1 = Square(op.Id, "A1", 52.2250, 5.8500, 300, TerrainType.Forest, poa: 0.30, priority: 1);
        var a2 = Square(op.Id, "A2", 52.2250, 5.8545, 300, TerrainType.Heath, poa: 0.20, priority: 2);
        var b1 = Square(op.Id, "B1", 52.2220, 5.8500, 250, TerrainType.Mixed, poa: 0.25, priority: 1);

        var opd1 = new Assignment
        {
            OperationId = op.Id, Code = "OPD-01", SegmentId = a1.Id, TeamId = team.Id,
            Method = SearchMethod.LineSearch, PlannedSpacingMeters = 10, Status = AssignmentStatus.Issued,
            IssuedAt = DateTimeOffset.UtcNow.AddMinutes(-10),
            Instructions = "Linie noord → zuid, start bij de slagboom. Let op de greppel aan de oostkant.",
        };
        var opd2 = new Assignment
        {
            OperationId = op.Id, Code = "OPD-02", SegmentId = b1.Id, TeamId = team.Id,
            Method = SearchMethod.Hasty, PlannedSpacingMeters = 25, Status = AssignmentStatus.Issued,
            IssuedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            Instructions = "Snelle ronde langs paden en bankjes. Roepen en luisteren bij elk kruispunt.",
        };

        await store.SaveFromServerAsync(me);
        await store.SaveFromServerAsync(op);
        await store.SaveFromServerAsync(cp);
        await store.SaveFromServerAsync(team);
        await store.SaveFromServerAsync(membership);
        foreach (var s in new[] { a1, a2, b1 }) await store.SaveFromServerAsync(s);
        await store.SaveFromServerAsync(opd1);
        await store.SaveFromServerAsync(opd2);

        session.ActiveOperationId = op.Id;
        session.OperationTitle = $"{op.Code} · {op.Name}";
        Preferences.Default.Set(DemoOperationKey, op.Id.ToString());
    }

    private static Segment Square(Guid opId, string code, double lat, double lon, double sizeMeters,
        TerrainType terrain, double poa, int priority)
    {
        double dLat = sizeMeters / 111_195.0;
        double dLon = sizeMeters / (111_195.0 * Math.Cos(lat * Math.PI / 180));
        return new Segment
        {
            OperationId = opId, Code = code, Terrain = terrain, ProbabilityOfArea = poa, Priority = priority,
            Status = SegmentStatus.Assigned,
            Boundary = [new GeoPosition(lat, lon), new(lat, lon + dLon), new(lat - dLat, lon + dLon), new(lat - dLat, lon)],
        };
    }
}
