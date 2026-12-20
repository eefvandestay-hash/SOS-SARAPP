using System.Globalization;
using System.Text.Json;

namespace Spoor.Core.Geo;

/// <summary>Eén officiële UAS-geozone, vereenvoudigd voor dashboard en app.</summary>
/// <param name="Type">ED-318-type: PROHIBITED, REQ_AUTHORIZATION, CONDITIONAL.</param>
/// <param name="Kind">Kleurcategorie: prohibited, authorization, airtraffic, sensitive, limited.</param>
/// <param name="Message">Toelichting van de overheid (Nederlands, anders Engels).</param>
/// <param name="Schedule">Tijden waarop de zone geldt, of null als altijd.</param>
/// <param name="Polygons">Buitenringen in WGS84 (cirkels zijn omgezet naar vlakken).</param>
public sealed record GeoZone(
    string Id,
    string Name,
    string Type,
    string Kind,
    string Reason,
    string? Message,
    string Conditions,
    string Lower,
    string Upper,
    double LowerMeters,
    string? Schedule,
    IReadOnlyList<IReadOnlyList<GeoPosition>> Polygons);

public sealed record GeoZoneSet(
    string Name,
    string Provider,
    DateTimeOffset? ValidFrom,
    DateTimeOffset? ValidTo,
    DateTimeOffset? Issued,
    DateTimeOffset ImportedAt,
    IReadOnlyList<GeoZone> Zones);

/// <summary>
/// Leest een zoneringsbestand in EUROCAE ED-318-formaat (GeoJSON met UAS-geozones),
/// zoals het ministerie van IenW publiceert.
/// </summary>
public static class Ed318
{
    private const int CirclePoints = 48;

    public static GeoZoneSet Parse(string json, DateTimeOffset importedAt)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Str(root, "type") != "FeatureCollection"
            || !root.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Array)
            throw new FormatException("Geen ED-318-zoneringsbestand (FeatureCollection met features verwacht).");

        var meta = root.TryGetProperty("metadata", out var m) && m.ValueKind == JsonValueKind.Object ? m : default;
        var zones = new List<GeoZone>();
        foreach (var f in features.EnumerateArray())
            if (ParseZone(f) is { } z) zones.Add(z);

        if (zones.Count == 0) throw new FormatException("Het bestand bevat geen bruikbare zones.");

        return new GeoZoneSet(
            Str(root, "name") ?? "UAS-geozones",
            meta.ValueKind == JsonValueKind.Object ? Text(meta, "provider") ?? "" : "",
            meta.ValueKind == JsonValueKind.Object ? Date(meta, "validFrom") : null,
            meta.ValueKind == JsonValueKind.Object ? Date(meta, "validTo") : null,
            meta.ValueKind == JsonValueKind.Object ? Date(meta, "issued") : null,
            importedAt,
            zones);
    }

    private static GeoZone? ParseZone(JsonElement f)
    {
        if (!f.TryGetProperty("geometry", out var geo) || !f.TryGetProperty("properties", out var p)) return null;

        var polygons = new List<IReadOnlyList<GeoPosition>>();
        string geoType = Str(geo, "type") ?? "";
        if (geoType == "Polygon" && geo.TryGetProperty("coordinates", out var pc))
            AddPolygon(polygons, pc);
        else if (geoType == "MultiPolygon" && geo.TryGetProperty("coordinates", out var mpc))
            foreach (var poly in mpc.EnumerateArray()) AddPolygon(polygons, poly);
        else if (geoType == "Point" && geo.TryGetProperty("coordinates", out var pt) && pt.GetArrayLength() >= 2
                 && geo.TryGetProperty("extent", out var ext) && Num(ext, "radius") is { } radius and > 0)
            polygons.Add(Circle(pt[1].GetDouble(), pt[0].GetDouble(), radius));
        if (polygons.Count == 0) return null;

        string type = Str(p, "type") ?? "CONDITIONAL";
        string reason = p.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.Array && r.GetArrayLength() > 0
            ? string.Join(",", r.EnumerateArray().Select(x => x.GetString())) : "OTHER";
        string? message = Text(p, "message");
        string conditions = Str(p, "restrictionConditions") ?? "";

        var layer = geo.TryGetProperty("layer", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
        double lower = layer.ValueKind == JsonValueKind.Object ? Num(layer, "lower") ?? 0 : 0;
        double upper = layer.ValueKind == JsonValueKind.Object ? Num(layer, "upper") ?? 0 : 0;
        string uom = layer.ValueKind == JsonValueKind.Object ? Str(layer, "uom") ?? "m" : "m";
        string lowerRef = layer.ValueKind == JsonValueKind.Object ? Str(layer, "lowerReference") ?? "AGL" : "AGL";
        string upperRef = layer.ValueKind == JsonValueKind.Object ? Str(layer, "upperReference") ?? "AGL" : "AGL";
        double toMeters = uom.Equals("ft", StringComparison.OrdinalIgnoreCase) ? 0.3048 : 1;

        return new GeoZone(
            Str(p, "identifier") ?? Guid.NewGuid().ToString("N"),
            Text(p, "name") ?? Str(p, "identifier") ?? "Zone",
            type,
            KindOf(type, reason, message),
            reason,
            message,
            conditions,
            Height(lower, uom, lowerRef),
            Height(upper, uom, upperRef),
            lower * toMeters,
            Schedule(p),
            polygons);
    }

    /// <summary>Kleurcategorie: verboden en toestemming vereist eerst, daarna de reden.</summary>
    public static string KindOf(string type, string reason, string? message) => type switch
    {
        "PROHIBITED" => "prohibited",
        "REQ_AUTHORIZATION" => "authorization",
        _ when message is not null && message.Contains("toegestaan tot", StringComparison.OrdinalIgnoreCase) => "limited",
        _ when reason.Contains("AIR_TRAFFIC") => "airtraffic",
        _ => "sensitive",
    };

    /// <summary>Cirkel als veelhoek (afwijking ≤ 0,2% van de straal bij 48 punten).</summary>
    public static IReadOnlyList<GeoPosition> Circle(double lat, double lon, double radiusMeters)
    {
        const double R = 6_371_008.8;
        double dLat = radiusMeters / R * 180 / Math.PI;
        double dLon = dLat / Math.Cos(lat * Math.PI / 180);
        var pts = new List<GeoPosition>(CirclePoints);
        for (int i = 0; i < CirclePoints; i++)
        {
            double a = 2 * Math.PI * i / CirclePoints;
            pts.Add(new GeoPosition(Math.Round(lat + dLat * Math.Cos(a), 6), Math.Round(lon + dLon * Math.Sin(a), 6)));
        }
        return pts;
    }

    private static void AddPolygon(List<IReadOnlyList<GeoPosition>> list, JsonElement polygon)
    {
        var ring = polygon.EnumerateArray().FirstOrDefault();
        if (ring.ValueKind != JsonValueKind.Array) return;
        var pts = ring.EnumerateArray()
            .Where(c => c.ValueKind == JsonValueKind.Array && c.GetArrayLength() >= 2)
            .Select(c => new GeoPosition(Math.Round(c[1].GetDouble(), 6), Math.Round(c[0].GetDouble(), 6)))
            .ToList();
        if (pts.Count > 1 && pts[0] == pts[^1]) pts.RemoveAt(pts.Count - 1); // ring niet dubbel sluiten
        if (pts.Count >= 3) list.Add(pts);
    }

    private static string Height(double value, string uom, string reference) =>
        value == 0 && reference == "AGL" ? "grond" : $"{value.ToString("0", CultureInfo.InvariantCulture)} {uom} {reference}";

    private static readonly Dictionary<string, string> Days = new()
    {
        ["MON"] = "ma", ["TUE"] = "di", ["WED"] = "wo", ["THU"] = "do", ["FRI"] = "vr", ["SAT"] = "za", ["SUN"] = "zo",
        ["ANY"] = "dagelijks",
    };

    /// <summary>Tijden waarop de zone geldt, bijv. "ma, di, wo, do, vr 06:00–23:00 UTC". Null = altijd.</summary>
    private static string? Schedule(JsonElement p)
    {
        if (!p.TryGetProperty("limitedApplicability", out var la) || la.ValueKind != JsonValueKind.Array) return null;
        var parts = new List<string>();
        foreach (var a in la.EnumerateArray())
        {
            if (!a.TryGetProperty("schedule", out var sch) || sch.ValueKind != JsonValueKind.Array) continue;
            var groups = sch.EnumerateArray()
                .Select(s => (Days: s.TryGetProperty("day", out var d) && d.ValueKind == JsonValueKind.Array
                                 ? d.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [],
                              Time: $"{Clock(Str(s, "startTime"))}–{Clock(Str(s, "endTime"))}"))
                .GroupBy(x => x.Time)
                .Select(g => $"{string.Join(", ", g.SelectMany(x => x.Days).Distinct().Select(d => Days.GetValueOrDefault(d, d)))} {g.Key} UTC");
            parts.AddRange(groups);
        }
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static string Clock(string? t) => t is { Length: >= 5 } ? t[..5] : "?";

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        Str(e, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    /// <summary>Meertalige tekst ([{text, lang}]): Nederlands, anders de eerste.</summary>
    private static string? Text(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.String) return v.GetString();
        if (v.ValueKind != JsonValueKind.Array) return null;
        string? first = null;
        foreach (var t in v.EnumerateArray())
        {
            string? text = Str(t, "text");
            first ??= text;
            if (Str(t, "lang")?.StartsWith("nl", StringComparison.OrdinalIgnoreCase) == true) return text;
        }
        return first;
    }
}
