namespace Spoor.Core.Domain;

[Flags]
public enum MemberRole
{
    None = 0,
    Searcher = 1,        // Zoeker
    TeamLeader = 2,      // Teamleider
    SearchManager = 4,   // Zoekleider / commandopost
    DronePilot = 8,      // Dronepiloot
    Administrator = 16,  // Beheer van leden en toestellen
}

public enum OperationStatus
{
    Preparation = 0,  // Voorbereiding
    Active = 1,       // Actief
    Suspended = 2,    // Gepauzeerd (nacht, weer)
    Completed = 3,    // Afgerond
    Cancelled = 4,    // Geannuleerd
}

/// <summary>Profiel van de vermiste; bepaalt de kansringen rond het startpunt.</summary>
public enum LostPersonCategory
{
    Unknown = 0,
    Dementia,
    Child1To3,
    Child4To6,
    Child7To12,
    Youth13To15,
    Hiker,
    Runner,
    Cyclist,
    Autism,
    MentalIllness,
    Despondent,   // Suïciderisico
    Intoxicated,
    Other,
}

public enum KeyLocationType
{
    LastKnownPoint,        // LKP – laatst bekende positie
    PointLastSeen,         // PLS – laatst gezien door getuige
    InitialPlanningPoint,  // IPP – startpunt voor de planning
    CommandPost,           // Commandopost
    Staging,               // Verzamelpunt
    Vehicle,               // Gevonden voertuig/fiets
    Other,
}

public enum TerrainType
{
    Unknown = 0,
    OpenField,     // Weiland/akker
    Heath,         // Heide
    Forest,        // Bos
    DenseUndergrowth,
    Dunes,
    Water,         // Oevers, sloten, plassen
    Urban,
    Mixed,
}

public enum SegmentStatus
{
    Draft = 0,       // Concept
    Planned = 1,     // Klaar voor toewijzing
    Assigned = 2,    // Toegewezen
    InProgress = 3,  // Bezig
    Searched = 4,    // Doorzocht
    Closed = 5,      // Afgesloten (voldoende POD)
}

public enum TeamType
{
    Foot,     // Te voet
    K9,       // Speurhond
    Drone,
    Bicycle,
    Vehicle,
    Boat,
    Mounted,  // Te paard
}

public enum SearchMethod
{
    Hasty,       // Snelle zoekactie langs paden/hotspots
    LineSearch,  // Linie
    Grid,        // Raster
    Perimeter,   // Afzetting / randen
    Attraction,  // Roepen, licht, geluid
    Drone,
    K9,
    Other,
}

/// <summary>Volgorde is belangrijk: zie <c>StatusRules</c>. Cancelled staat bewust los.</summary>
public enum AssignmentStatus
{
    Draft = 0,       // Concept
    Issued = 1,      // Uitgegeven aan team
    Accepted = 2,    // Gezien/geaccepteerd op toestel
    InProgress = 3,  // Bezig
    Completed = 4,   // Afgerond, debriefing open
    Debriefed = 5,   // Debriefing verwerkt
    Cancelled = 99,  // Ingetrokken door zoekleider
}

public enum TrackKind
{
    Foot,
    Drone,
    Vehicle,
    Boat,
    Imported,  // GPX/DJI-log achteraf ingelezen
}

public enum ClueType
{
    Person,        // Vermiste zelf
    Clothing,
    Object,
    Footprint,     // Spoor
    Witness,       // Getuige/verklaring
    Scent,         // Aanslag hond
    Other,
}

public enum ClueStatus
{
    New = 0,          // Nieuw
    Acknowledged = 1, // Gezien door commandopost
    Relevant = 2,
    NotRelevant = 3,
    Confirmed = 4,    // Bevestigd van de vermiste
}

public enum CheckPointSource
{
    ColourScan,   // Treffer uit Kleurscan
    Manual,       // Handmatig door zoekleider
    Tip,          // Melding van publiek/politie
    Thermal,      // Toekomst: thermische drone
}

/// <summary>Volgorde is belangrijk: zie <c>StatusRules</c>.</summary>
public enum CheckPointStatus
{
    Open = 0,
    Assigned = 1,
    EnRoute = 2,             // Onderweg
    CheckedNothing = 3,      // Gecontroleerd, niets gevonden
    CheckedClueFound = 4,    // Gecontroleerd, waarneming gemaakt
    Dismissed = 98,          // Vervallen (bijv. dubbel)
}

public enum LogCategory
{
    System,
    Operation,
    Assignment,
    Clue,
    CheckPoint,
    Radio,       // Handmatige notitie van communicatie
    Safety,      // Veiligheid/ongeval eigen mensen
    Note,
}

public enum DevicePlatform
{
    Android,
    iOS,
    Windows,
    Web,
}
