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
