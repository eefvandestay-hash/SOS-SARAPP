using Spoor.Core.Domain;

namespace Spoor.Core.Sync;

// Contracten tussen app, dashboard en server (naast push/pull in SyncContracts).

/// <summary>Aanmelden bij een zoekactie met de code die de zoekleider toont.</summary>
public sealed record JoinRequest(
    string Code,
    string DisplayName,
    string? Callsign,
    Guid DeviceId,
    string Platform,
    string AppVersion);

public sealed record JoinResponse(
    string Token,
    Guid MemberId,
    Guid OperationId,
    string OperationCode,
    string OperationName,
    MemberRole Roles);

public sealed record AdminLoginRequest(string Password);

public sealed record AdminLoginResponse(string Token);

public sealed record CreateOperationRequest(string Name, string? Code, bool WithDemoData);

public sealed record OperationSummary(
    Guid Id,
    string Code,
    string Name,
    OperationStatus Status,
    string? JoinCode,
    DateTimeOffset CreatedAt,
    int Members,
    int Clues);

/// <summary>Laatst bekende positie van een zoeker (voor de commandopost).</summary>
public sealed record LivePosition(
    Guid MemberId,
    string Name,
    string? Callsign,
    Guid? TeamId,
    Guid? AssignmentId,
    double Latitude,
    double Longitude,
    double? AccuracyMeters,
    DateTimeOffset Timestamp);

/// <summary>Track voor het dashboard (punten vereenvoudigd tot [lat, lon]).</summary>
public sealed record TrackOverview(
    Guid TrackId,
    Guid MemberId,
    Guid? TeamId,
    Guid? AssignmentId,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    double LengthMeters,
    IReadOnlyList<double[]> Points);

/// <summary>Alles wat de commandopost van één actie nodig heeft.</summary>
public sealed record OperationOverview(
    Operation Operation,
    string? JoinCode,
    IReadOnlyList<Member> Members,
    IReadOnlyList<Team> Teams,
    IReadOnlyList<TeamMembership> Memberships,
    IReadOnlyList<Segment> Segments,
    IReadOnlyList<Assignment> Assignments,
    IReadOnlyList<Clue> Clues,
    IReadOnlyList<CheckPoint> CheckPoints,
    IReadOnlyList<Attachment> Attachments,
    IReadOnlyList<KeyLocation> KeyLocations,
    IReadOnlyList<LivePosition> Positions,
    IReadOnlyList<TrackOverview> Tracks,
    IReadOnlyList<LogEntry> Log,
    DateTimeOffset ServerTime);

/// <summary>Luchtruimzone (uit openAIP), vereenvoudigd voor dashboard en app.</summary>
/// <param name="Type">Leesbaar type, bijv. "CTR", "Beperkt gebied (R)".</param>
/// <param name="Kind">Categorie voor de kleur: ctr, restricted, prohibited, danger, atz, other.</param>
/// <param name="Lower">Ondergrens als tekst, bijv. "GND" of "1500 ft MSL".</param>
/// <param name="Polygons">Buitenringen in WGS84.</param>
public sealed record Airspace(
    string Id,
    string Name,
    string Type,
    string Kind,
    string? IcaoClass,
    string Lower,
    string Upper,
    double? LowerMeters,
    IReadOnlyList<IReadOnlyList<Spoor.Core.Geo.GeoPosition>> Polygons);

public sealed record AirspaceSet(
    DateTimeOffset FetchedAt,
    string Source,
    string Attribution,
    IReadOnlyList<Airspace> Items);
