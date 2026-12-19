using Spoor.Core.Domain;

namespace Spoor.App.Services;

/// <summary>Nederlandse weergavenamen voor enums.</summary>
public static class DutchText
{
    public static string Of(AssignmentStatus s) => s switch
    {
        AssignmentStatus.Draft => "Concept",
        AssignmentStatus.Issued => "Nieuw",
        AssignmentStatus.Accepted => "Gezien",
        AssignmentStatus.InProgress => "Bezig",
        AssignmentStatus.Completed => "Afgerond",
        AssignmentStatus.Debriefed => "Gedebrieft",
        AssignmentStatus.Cancelled => "Ingetrokken",
        _ => s.ToString(),
    };

    public static Color ColourOf(AssignmentStatus s) => s switch
    {
        AssignmentStatus.Issued => Color.FromArgb("#F57C00"),
        AssignmentStatus.Accepted => Color.FromArgb("#1E88E5"),
        AssignmentStatus.InProgress => Color.FromArgb("#2E7D32"),
        AssignmentStatus.Completed or AssignmentStatus.Debriefed => Color.FromArgb("#6B7280"),
        AssignmentStatus.Cancelled => Color.FromArgb("#C62828"),
        _ => Color.FromArgb("#9CA3AF"),
    };

    public static string Of(SearchMethod m) => m switch
    {
        SearchMethod.Hasty => "Snelle zoekactie",
        SearchMethod.LineSearch => "Linie",
        SearchMethod.Grid => "Raster",
        SearchMethod.Perimeter => "Afzetting",
        SearchMethod.Attraction => "Roepen/attractie",
        SearchMethod.Drone => "Drone",
        SearchMethod.K9 => "Speurhond",
        _ => "Overig",
    };

    public static string Of(TerrainType t) => t switch
    {
        TerrainType.OpenField => "Open veld",
        TerrainType.Heath => "Heide",
        TerrainType.Forest => "Bos",
        TerrainType.DenseUndergrowth => "Dichte begroeiing",
        TerrainType.Dunes => "Duinen",
        TerrainType.Water => "Water/oevers",
        TerrainType.Urban => "Bebouwd",
        TerrainType.Mixed => "Gemengd",
        _ => "Onbekend",
    };

    public static string Of(ClueType t) => t switch
    {
        ClueType.Person => "Persoon",
        ClueType.Clothing => "Kleding",
        ClueType.Object => "Voorwerp",
        ClueType.Footprint => "Spoor",
        ClueType.Witness => "Getuige",
        ClueType.Scent => "Aanslag hond",
        _ => "Overig",
    };

    public static string Hectares(double squareMeters) => $"{squareMeters / 10_000:0.0} ha";

    public static string Distance(double meters) =>
        meters < 1000 ? $"{meters:0} m" : $"{meters / 1000:0.00} km";

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
}
