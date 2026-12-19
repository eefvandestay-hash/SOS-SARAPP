using Spoor.Core.Common;
using Spoor.Core.Geo;

namespace Spoor.Core.Domain;

/// <summary>Zoeksector: een stuk gebied dat één team in één opdracht kan afzoeken.</summary>
[SyncPolicy(ConflictPolicy.ServerWins, Order = 40)]
public sealed class Segment : OperationEntity
{
    /// <summary>Korte code voor op de kaart en over de portofoon, bijv. "B3".</summary>
    public string Code { get; set; } = "";
    public string? Name { get; set; }

    /// <summary>Buitengrens als gesloten ring (eerste punt niet herhalen).</summary>
    public List<GeoPosition> Boundary { get; set; } = [];

    public TerrainType Terrain { get; set; }

    /// <summary>POA: kans dat de vermiste in deze sector is (0..1), vastgesteld door de zoekleider.</summary>
    public double ProbabilityOfArea { get; set; }

    /// <summary>Cumulatieve POD over alle afgeronde opdrachten in deze sector (0..1).</summary>
    public double CumulativePod { get; set; }

    /// <summary>1 = hoogste prioriteit.</summary>
    public int Priority { get; set; } = 3;

    public SegmentStatus Status { get; set; } = SegmentStatus.Draft;
    public string? Notes { get; set; }

    public double AreaSquareMeters => GeoMath.PolygonAreaSquareMeters(Boundary);

    /// <summary>
    /// Kans op succes (POS) die nog in deze sector zit: POA × (1 − cumulatieve POD).
    /// Hoog getal = hier valt het meest te winnen.
    /// </summary>
    public double RemainingProbability => ProbabilityOfArea * (1 - CumulativePod);
}

/// <summary>Een zoekteam binnen een actie (te voet, hond, drone, ...).</summary>
[SyncPolicy(ConflictPolicy.ServerWins, Order = 40)]
public sealed class Team : OperationEntity
{
    /// <summary>Roepnaam van het team, bijv. "Team Bravo".</summary>
    public string Callsign { get; set; } = "";
    public TeamType Type { get; set; } = TeamType.Foot;
    public Guid? LeaderMemberId { get; set; }

    /// <summary>Kleur op de kaart (#RRGGBB).</summary>
    public string ColourHex { get; set; } = "#E53935";
    public bool IsDisbanded { get; set; }
}

/// <summary>Wie zat wanneer in welk team. Leden kunnen tijdens een actie wisselen.</summary>
[SyncPolicy(ConflictPolicy.LastWriterWins, Order = 50)]
public sealed class TeamMembership : OperationEntity
{
    public Guid TeamId { get; set; }
    public Guid MemberId { get; set; }
    public DateTimeOffset JoinedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LeftAt { get; set; }
}

/// <summary>
/// Opdracht: team X zoekt sector Y met methode Z. Dit is de eenheid waarop
/// dekking en POD worden vastgelegd ("borgen").
/// </summary>
[SyncPolicy(ConflictPolicy.StatusProgression, Order = 60)]
public sealed class Assignment : OperationEntity
{
    /// <summary>Volgnummer binnen de actie, bijv. "OPD-07".</summary>
    public string Code { get; set; } = "";
    public Guid SegmentId { get; set; }
    public Guid TeamId { get; set; }

    public SearchMethod Method { get; set; } = SearchMethod.LineSearch;
    public double PlannedSpacingMeters { get; set; } = 10;
    public string? Instructions { get; set; }

    public AssignmentStatus Status { get; set; } = AssignmentStatus.Draft;
    public DateTimeOffset? IssuedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    // --- Debriefing (door teamleider in het veld ingevuld) ---

    /// <summary>Geschat percentage van de sector dat echt doorzocht is (0..100).</summary>
    public double? ReportedCoveragePercent { get; set; }

    /// <summary>Berekende dekking uit de GPS-tracks (0..1), door de app/server ingevuld.</summary>
    public double? TrackCoverage { get; set; }

    /// <summary>POD die voor deze opdracht is vastgesteld (0..1).</summary>
    public double? EstimatedPod { get; set; }

    public string? DebriefNotes { get; set; }
    /// <summary>Wat het zoeken lastig maakte: begroeiing, water, hekken, ...</summary>
    public string? Obstacles { get; set; }
}
