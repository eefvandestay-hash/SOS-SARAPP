using Spoor.Core.Common;
using Spoor.Core.Geo;

namespace Spoor.Core.Domain;

/// <summary>Zoekactie: de bovenste laag. Alles in het veld hangt hieronder.</summary>
[SyncPolicy(ConflictPolicy.ServerWins, Order = 20)]
public sealed class Operation : Entity
{
    /// <summary>Leesbare code, bijv. "2026-014".</summary>
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public OperationStatus Status { get; set; } = OperationStatus.Preparation;

    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>Aanvrager, bijv. "Politie Oost-Nederland" of een referentienummer.</summary>
    public string? RequestedBy { get; set; }
    public string? ExternalReference { get; set; }

    /// <summary>Gemiddelde inzetafstand tussen zoekers (m) als standaard voor nieuwe opdrachten.</summary>
    public double DefaultSpacingMeters { get; set; } = 10;

    public string? Notes { get; set; }
}

/// <summary>
/// De vermiste persoon. Bevat bijzondere persoonsgegevens: alleen zichtbaar voor zoekleiders
/// en teamleiders, versleuteld op het toestel, verwijderen na afloop volgens bewaartermijn.
/// </summary>
[SyncPolicy(ConflictPolicy.ServerWins, Order = 30)]
[Sensitive]
public sealed class MissingPerson : OperationEntity
{
    public string DisplayName { get; set; } = "";
    public int? AgeYears { get; set; }
    public LostPersonCategory Category { get; set; }
    public string? PhysicalDescription { get; set; }
    public string? ClothingDescription { get; set; }

    /// <summary>
    /// Kledingkleuren als hex (#RRGGBB). Kleurscan gebruikt deze als zoekkleuren voor dronefoto's.
    /// </summary>
    public List<string> ClothingColoursHex { get; set; } = [];

    public DateTimeOffset? LastSeenAt { get; set; }
    public string? CircumstancesNotes { get; set; }
}

/// <summary>Belangrijke punten: LKP, PLS, IPP, commandopost, verzamelpunt.</summary>
[SyncPolicy(ConflictPolicy.ServerWins, Order = 30)]
public sealed class KeyLocation : OperationEntity
{
    public KeyLocationType Type { get; set; }
    public string Label { get; set; } = "";
    public GeoPosition Position { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    public string? Notes { get; set; }
}
