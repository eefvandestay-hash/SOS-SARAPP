using Spoor.Core.Common;
using Spoor.Core.Geo;

namespace Spoor.Core.Domain;

/// <summary>
/// GPS-track van één zoeker op één toestel. Een nieuwe track begint bij elke opdracht
/// of herstart van tracking. De punten zelf staan in <see cref="TrackPoint"/>.
/// </summary>
[SyncPolicy(ConflictPolicy.LastWriterWins, Order = 70)]
public sealed class Track : OperationEntity
{
    public Guid MemberId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid? AssignmentId { get; set; }
    public Guid? TeamId { get; set; }
    public TrackKind Kind { get; set; } = TrackKind.Foot;

    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>Wordt bijgewerkt terwijl punten binnenkomen (samenvatting voor lijsten).</summary>
    public int PointCount { get; set; }
    public double LengthMeters { get; set; }
}

/// <summary>
/// Eén GPS-punt. Bewust geen <see cref="Entity"/>: er zijn er tienduizenden per actie.
/// Sleutel = (TrackId, Sequence). Alleen toevoegen, nooit wijzigen; sync in batches.
/// </summary>
public sealed class TrackPoint
{
    public Guid TrackId { get; set; }
    /// <summary>Oplopend per track, begint bij 0. Maakt opnieuw versturen veilig (idempotent).</summary>
    public int Sequence { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? AltitudeMeters { get; set; }
    public double? AccuracyMeters { get; set; }
    public double? SpeedMetersPerSecond { get; set; }
    public double? BearingDegrees { get; set; }

    public GeoPosition ToPosition() => new(Latitude, Longitude, AltitudeMeters, AccuracyMeters);
}

/// <summary>Waarneming/vondst in het veld: kledingstuk, voorwerp, spoor, getuige of de persoon zelf.</summary>
[SyncPolicy(ConflictPolicy.StatusProgression, Order = 80)]
public sealed class Clue : OperationEntity
{
    /// <summary>Volgnummer binnen de actie, bijv. "W-012".</summary>
    public string Code { get; set; } = "";
    public ClueType Type { get; set; }
    public string Description { get; set; } = "";
    public GeoPosition Position { get; set; }
    public DateTimeOffset ObservedAt { get; set; } = DateTimeOffset.UtcNow;

    public Guid ReportedByMemberId { get; set; }
    public Guid? AssignmentId { get; set; }
    public Guid? TeamId { get; set; }

    /// <summary>Als deze waarneming het resultaat is van een controlepunt.</summary>
    public Guid? CheckPointId { get; set; }

    /// <summary>Is het voorwerp ter plaatse gelaten (voor politie/sporenonderzoek)?</summary>
    public bool LeftInPlace { get; set; } = true;

    public ClueStatus Status { get; set; } = ClueStatus.New;
    public string? AssessmentNotes { get; set; }
}

/// <summary>
/// Te controleren punt, meestal een kleurtreffer uit Kleurscan. Wordt naar het dichtstbijzijnde
/// team gestuurd; het team meldt "niets" of maakt een <see cref="Clue"/>.
/// </summary>
[SyncPolicy(ConflictPolicy.StatusProgression, Order = 80)]
public sealed class CheckPoint : OperationEntity
{
    public string Code { get; set; } = "";
    public CheckPointSource Source { get; set; }
    public GeoPosition Position { get; set; }
    public string? Description { get; set; }

    // --- Herkomst uit Kleurscan ---
    public string? MatchedColourHex { get; set; }
    /// <summary>Score/zekerheid van de treffer (0..1).</summary>
    public double? MatchScore { get; set; }
    /// <summary>Bronfoto (bestandsnaam of Kleurscan-id) zodat de commandopost terug kan kijken.</summary>
    public string? SourceImageReference { get; set; }
    /// <summary>Uitsnede van de treffer als bijlage, zodat het team weet waar het naar zoekt.</summary>
    public Guid? PreviewAttachmentId { get; set; }

    // --- Afhandeling ---
    public Guid? AssignedTeamId { get; set; }
    public CheckPointStatus Status { get; set; } = CheckPointStatus.Open;
    public Guid? CheckedByMemberId { get; set; }
    public DateTimeOffset? CheckedAt { get; set; }
    public Guid? ResultClueId { get; set; }
    public string? ResultNotes { get; set; }
}

/// <summary>
/// Metadata van een foto of ander bestand. Het bestand zelf wordt los van de gegevens
/// geüpload (pas bij goed bereik/wifi), zodat posities en meldingen nooit op foto's wachten.
/// </summary>
[SyncPolicy(ConflictPolicy.AppendOnly, Order = 90)]
public sealed class Attachment : OperationEntity
{
    /// <summary>Type eigenaar, bijv. nameof(Clue).</summary>
    public string OwnerType { get; set; } = "";
    public Guid OwnerId { get; set; }

    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "image/jpeg";
    public long SizeBytes { get; set; }
    /// <summary>Hash van de inhoud: integriteit (bewijswaarde) en dubbele uploads voorkomen.</summary>
    public string Sha256 { get; set; } = "";

    public DateTimeOffset? CapturedAt { get; set; }
    public GeoPosition? Position { get; set; }

    /// <summary>Gezet door de server zodra het bestand binnen is.</summary>
    public string? RemoteUri { get; set; }
}

/// <summary>Logboekregel. Alleen toevoegen: dit is de tijdlijn voor het eindverslag.</summary>
[SyncPolicy(ConflictPolicy.AppendOnly, Order = 90)]
public sealed class LogEntry : OperationEntity
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public Guid? MemberId { get; set; }
    public LogCategory Category { get; set; }
    public string Message { get; set; } = "";

    public string? RelatedEntityType { get; set; }
    public Guid? RelatedEntityId { get; set; }
    public GeoPosition? Position { get; set; }
}
