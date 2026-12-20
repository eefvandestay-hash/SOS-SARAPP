using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Spoor.Core.Sync;

/// <summary>Eén kleurtreffer (of ander te controleren punt) om in SPOOR te zetten.</summary>
public sealed record CheckPointInput(
    double Latitude,
    double Longitude,
    string? Name = null,
    string? Description = null,
    string? ColourHex = null,
    double? Score = null,
    string? ImageReference = null);

public sealed record CheckPointImportResult(int Created, int Skipped, int AssignedToTeam, IReadOnlyList<string> Codes);

/// <summary>
/// Leest kleurtreffers uit een export van Kleurscan (of een ander programma): GPX-waypoints,
/// KML-placemarks, CSV (lat;lon;…) of JSON (lijst van CheckPointInput).
/// Een kleur als #RRGGBB in naam of omschrijving wordt herkend.
/// </summary>
public static partial class CheckPointImport
{
    public static IReadOnlyList<CheckPointInput> Parse(string fileName, string content)
    {
        string ext = Path.GetExtension(fileName).ToLowerInvariant();
        string trimmed = content.TrimStart('\uFEFF', ' ', '\r', '\n', '\t');

        var list = ext switch
        {
            ".gpx" => ParseGpx(trimmed),
            ".kml" => ParseKml(trimmed),
            ".csv" or ".txt" => ParseCsv(trimmed),
            ".json" => ParseJson(trimmed),
            _ when trimmed.StartsWith('<') => trimmed.Contains("<kml", StringComparison.OrdinalIgnoreCase) ? ParseKml(trimmed) : ParseGpx(trimmed),
            _ when trimmed.StartsWith('[') || trimmed.StartsWith('{') => ParseJson(trimmed),
            _ => ParseCsv(trimmed),
        };
        return list.Where(p => p.Latitude is >= -90 and <= 90 && p.Longitude is >= -180 and <= 180
                               && !(p.Latitude == 0 && p.Longitude == 0)).ToList();
    }

    private static List<CheckPointInput> ParseGpx(string xml)
    {
        var doc = XDocument.Parse(xml);
        return doc.Descendants().Where(e => e.Name.LocalName == "wpt")
            .Select(w =>
            {
                string? name = Child(w, "name"), desc = Child(w, "desc") ?? Child(w, "cmt");
                return new CheckPointInput(
                    D(w.Attribute("lat")?.Value), D(w.Attribute("lon")?.Value),
                    name, desc, FindColour(name, desc), FindScore(name, desc), Link(w));
            })
            .ToList();
    }

    private static List<CheckPointInput> ParseKml(string xml)
    {
        var doc = XDocument.Parse(xml);
        var result = new List<CheckPointInput>();
        foreach (var pm in doc.Descendants().Where(e => e.Name.LocalName == "Placemark"))
        {
            var coords = pm.Descendants().FirstOrDefault(e => e.Name.LocalName == "Point")?
                .Descendants().FirstOrDefault(e => e.Name.LocalName == "coordinates")?.Value.Trim();
            if (coords is null) continue;
            var parts = coords.Split(',', StringSplitOptions.TrimEntries); // KML: lon,lat[,alt]
            if (parts.Length < 2) continue;
            string? name = Child(pm, "name");
            string? desc = Child(pm, "description");
            if (desc is not null) desc = HtmlTag().Replace(desc, " ").Trim();
            result.Add(new CheckPointInput(D(parts[1]), D(parts[0]), name, desc, FindColour(name, desc), FindScore(name, desc)));
        }
        return result;
    }

    /// <summary>CSV met kopregel. Herkent kolommen lat/latitude/breedtegraad en lon/lng/longitude/lengtegraad.</summary>
    private static List<CheckPointInput> ParseCsv(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0) return [];
        char sep = lines[0].Count(c => c == ';') >= lines[0].Count(c => c == ',') ? ';' : ',';
        var header = lines[0].Split(sep).Select(h => h.Trim().Trim('"').ToLowerInvariant()).ToList();
        int Col(params string[] names) => header.FindIndex(h => names.Contains(h));

        int lat = Col("lat", "latitude", "breedtegraad", "y"), lon = Col("lon", "lng", "long", "longitude", "lengtegraad", "x");
        bool hasHeader = lat >= 0 && lon >= 0;
        if (!hasHeader) { lat = 0; lon = 1; }
        int name = Col("naam", "name", "titel", "title"), desc = Col("omschrijving", "description", "desc", "opmerking");
        int colour = Col("kleur", "colour", "color", "hex"), score = Col("score", "zekerheid", "confidence"), image = Col("foto", "image", "bestand", "file");

        var result = new List<CheckPointInput>();
        foreach (var line in lines.Skip(hasHeader ? 1 : 0))
        {
            var cells = line.Split(sep).Select(c => c.Trim().Trim('"')).ToArray();
            string? Get(int i) => i >= 0 && i < cells.Length && cells[i].Length > 0 ? cells[i] : null;
            if (Get(lat) is null || Get(lon) is null) continue;
            string? n = Get(name), d = Get(desc);
            result.Add(new CheckPointInput(D(Get(lat)), D(Get(lon)), n, d,
                NormaliseColour(Get(colour)) ?? FindColour(n, d), Get(score) is { } s ? D(s.TrimEnd('%')) is var v && v > 1 ? v / 100 : v : FindScore(n, d),
                Get(image)));
        }
        return result;
    }

    private static List<CheckPointInput> ParseJson(string json)
    {
        var list = json.TrimStart().StartsWith('{')
            ? JsonSerializer.Deserialize<JsonElement>(json).GetProperty("items").Deserialize<List<CheckPointInput>>(SpoorJson.Options)
            : JsonSerializer.Deserialize<List<CheckPointInput>>(json, SpoorJson.Options);
        return list ?? [];
    }

    // ---------- Hulp ----------

    private static string? Child(XElement e, string localName) =>
        e.Elements().FirstOrDefault(c => c.Name.LocalName == localName)?.Value.Trim() is { Length: > 0 } v ? v : null;

    private static string? Link(XElement wpt) =>
        wpt.Elements().FirstOrDefault(c => c.Name.LocalName == "link")?.Attribute("href")?.Value;

    private static double D(string? s) =>
        double.TryParse(s?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;

    public static string? FindColour(params string?[] texts)
    {
        foreach (var t in texts)
            if (t is not null && HexColour().Match(t) is { Success: true } m) return "#" + m.Groups[1].Value.ToUpperInvariant();
        return null;
    }

    private static string? NormaliseColour(string? s) =>
        s is null ? null : HexColour().Match(s.StartsWith('#') ? s : "#" + s) is { Success: true } m ? "#" + m.Groups[1].Value.ToUpperInvariant() : null;

    private static double? FindScore(params string?[] texts)
    {
        foreach (var t in texts)
            if (t is not null && ScoreText().Match(t) is { Success: true } m && double.TryParse(m.Groups[1].Value.Replace(',', '.'),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                return v > 1 ? v / 100 : v;
        return null;
    }

    [GeneratedRegex(@"#([0-9A-Fa-f]{6})\b")]
    private static partial Regex HexColour();

    [GeneratedRegex(@"(?:score|zekerheid|match)\s*[:=]?\s*([0-9]+(?:[.,][0-9]+)?)\s*%?", RegexOptions.IgnoreCase)]
    private static partial Regex ScoreText();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex HtmlTag();
}
