namespace Spoor.Core.Geo;

/// <summary>Welke zones gelden op een punt, en richting/afstand voor het veld.</summary>
public static class ZoneQuery
{
    /// <summary>Alle zones waarin het punt ligt, strengste eerst (verboden → toestemming → overig).</summary>
    public static IReadOnlyList<GeoZone> At(GeoZoneSet set, GeoPosition point) =>
        set.Zones
            .Where(z => z.Polygons.Any(ring => GeoMath.Contains(ring, point)))
            .OrderBy(z => z.Kind switch { "prohibited" => 0, "authorization" => 1, "airtraffic" => 2, "limited" => 3, _ => 4 })
            .ThenBy(z => z.Name)
            .ToList();

    public static string KindText(string kind) => kind switch
    {
        "prohibited" => "Verboden",
        "authorization" => "Toestemming nodig",
        "airtraffic" => "Luchtvaartterrein",
        "limited" => "Beperkt",
        "sensitive" => "Gevoelig gebied",
        _ => kind,
    };

    /// <summary>Leesbare samenvatting van één zone voor op de telefoon.</summary>
    public static string Describe(GeoZone z)
    {
        var lines = new List<string> { $"{KindText(z.Kind)} · {z.Lower} tot {z.Upper}" };
        if (!string.IsNullOrWhiteSpace(z.Schedule)) lines.Add($"Actief: {z.Schedule}");
        if (!string.IsNullOrWhiteSpace(z.Reason)) lines.Add($"Reden: {z.Reason}");
        if (!string.IsNullOrWhiteSpace(z.Conditions)) lines.Add($"Voorwaarden: {z.Conditions}");
        if (!string.IsNullOrWhiteSpace(z.Message)) lines.Add(z.Message!);
        return string.Join("\n", lines);
    }

    /// <summary>Alle zones op een punt als één tekst (voor een melding).</summary>
    public static string DescribeAll(IReadOnlyList<GeoZone> zones) =>
        zones.Count == 0
            ? "Geen dronezone op dit punt volgens het zoneringsbestand. Let op: de algemene regels (o.a. max. 120 m, zicht op de drone) gelden altijd."
            : string.Join("\n\n", zones.Select(z => $"■ {z.Name}\n{Describe(z)}"));

    /// <summary>Kompasrichting van a naar b in graden (0 = noord, 90 = oost).</summary>
    public static double BearingDegrees(GeoPosition a, GeoPosition b)
    {
        double φ1 = a.Latitude * Math.PI / 180, φ2 = b.Latitude * Math.PI / 180;
        double Δλ = (b.Longitude - a.Longitude) * Math.PI / 180;
        double y = Math.Sin(Δλ) * Math.Cos(φ2);
        double x = Math.Cos(φ1) * Math.Sin(φ2) - Math.Sin(φ1) * Math.Cos(φ2) * Math.Cos(Δλ);
        return (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
    }

    /// <summary>Windrichting in het Nederlands: N, NO, O, ZO, Z, ZW, W, NW.</summary>
    public static string CompassText(double bearing) =>
        new[] { "N", "NO", "O", "ZO", "Z", "ZW", "W", "NW" }[(int)Math.Round(bearing / 45) % 8];
}
