using System.Globalization;
using System.Text.Json;
using Spoor.Core.Geo;
using Spoor.Core.Sync;

namespace Spoor.Server.Services;

/// <summary>
/// Luchtruim van Nederland uit openAIP (open luchtvaartdata, licentie CC BY-NC 4.0).
/// De server haalt het één keer per dag op, houdt alleen zones die voor drones ertoe doen
/// (laag beginnend luchtruim, CTR/ATZ, verboden/beperkt/gevaarlijk gebied) en geeft het door aan dashboard en app.
/// Sleutel: omgevingsvariabele SPOOR_OPENAIP_KEY of het bestand data/openaip-key.txt.
/// </summary>
public sealed class OpenAipService(ServerOptions options, IHttpClientFactory httpFactory, TimeProvider time, ILogger<OpenAipService> logger)
{
    public const string DefaultApiUrl = "https://api.core.openaip.net/api";
    public const string Attribution = "Luchtruim © openAIP (CC BY-NC 4.0)";

    /// <summary>Zones die pas boven deze hoogte beginnen zijn voor drones (max. 120 m) niet relevant.</summary>
    public const double RelevantBelowMeters = 300;

    private static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(24);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AirspaceSet? _cached;

    private string CacheFile => Path.Combine(options.DataDirectory, "airspaces-nl.json");
    private string KeyFile => Path.Combine(options.DataDirectory, "openaip-key.txt");
    private string ApiUrl => string.IsNullOrWhiteSpace(options.OpenAipUrl) ? DefaultApiUrl : options.OpenAipUrl.TrimEnd('/');

    public string? ApiKey
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(options.OpenAipKey)) return options.OpenAipKey.Trim();
            try { return File.Exists(KeyFile) ? File.ReadAllText(KeyFile).Trim() is { Length: > 0 } k ? k : null : null; }
            catch (IOException) { return null; }
        }
    }

    /// <summary>Luchtruim ophalen (uit geheugen, bestand of openAIP). Null als er niets is en geen sleutel.</summary>
    public async Task<AirspaceSet?> GetAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (_cached is not null && now - _cached.FetchedAt < RefreshAfter) return _cached;

        await _gate.WaitAsync(ct);
        try
        {
            if (_cached is null && File.Exists(CacheFile))
            {
                try { _cached = SpoorJson.Deserialize<AirspaceSet>(await File.ReadAllTextAsync(CacheFile, ct)); }
                catch (Exception ex) { logger.LogWarning(ex, "Opgeslagen luchtruim onleesbaar, opnieuw ophalen"); }
            }
            if (_cached is not null && now - _cached.FetchedAt < RefreshAfter) return _cached;

            if (ApiKey is not { } key)
            {
                if (_cached is null)
                    logger.LogWarning("Luchtruim niet beschikbaar: geen openAIP-sleutel. Zet hem in {File} of in SPOOR_OPENAIP_KEY.", KeyFile);
                return _cached;
            }

            try
            {
                var fresh = await FetchAsync(key, ct);
                _cached = fresh;
                Directory.CreateDirectory(options.DataDirectory);
                await File.WriteAllTextAsync(CacheFile, SpoorJson.Serialize(fresh), ct);
                logger.LogInformation("Luchtruim bijgewerkt: {Count} zones van openAIP", fresh.Items.Count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Liever verouderd luchtruim dan niets; volgende aanvraag probeert opnieuw.
                logger.LogWarning("Luchtruim ophalen bij openAIP mislukt: {Message}", ex.Message);
            }
            return _cached;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<AirspaceSet> FetchAsync(string key, CancellationToken ct)
    {
        using var http = httpFactory.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(30);
        http.DefaultRequestHeaders.Add("x-openaip-api-key", key);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SPOOR-SAR/0.1");

        var items = new List<Airspace>();
        int page = 1, totalPages = 1;
        do
        {
            using var response = await http.GetAsync($"{ApiUrl}/airspaces?country=NL&limit=1000&page={page}", ct);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                throw new InvalidOperationException("openAIP weigert de API-sleutel (controleer data/openaip-key.txt).");
            response.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            totalPages = root.TryGetProperty("totalPages", out var tp) && tp.ValueKind == JsonValueKind.Number ? tp.GetInt32() : 1;
            if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var el in arr.EnumerateArray())
                    if (Map(el) is { } a && IsRelevant(a)) items.Add(a);
            page++;
        }
        while (page <= totalPages && page <= 20);

        return new AirspaceSet(time.GetUtcNow(), "openAIP", Attribution, items);
    }

    // ---------- Omzetten ----------

    /// <summary>openAIP-typecodes → (leesbaar, kleurcategorie). Onbekende codes blijven zichtbaar als "Luchtruim (type n)".</summary>
    public static (string Label, string Kind) TypeOf(int code) => code switch
    {
        1 => ("Beperkt gebied (R)", "restricted"),
        2 => ("Gevaarlijk gebied (D)", "danger"),
        3 => ("Verboden gebied (P)", "prohibited"),
        4 => ("CTR", "ctr"),
        5 => ("TMZ", "other"),
        6 => ("RMZ", "other"),
        7 => ("TMA", "other"),
        8 => ("TRA", "restricted"),
        9 => ("TSA", "restricted"),
        13 => ("ATZ", "atz"),
        14 => ("MATZ", "atz"),
        _ => ($"Luchtruim (type {code})", "other"),
    };

    /// <summary>FIR/UIR/luchtwegen e.d. zijn geen gebieden waar je als dronepiloot iets mee moet.</summary>
    private static readonly HashSet<int> IgnoredTypes = [10, 11, 12, 15, 16, 27];

    public static Airspace? Map(JsonElement el)
    {
        int type = el.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : 0;
        if (IgnoredTypes.Contains(type)) return null;
        if (!el.TryGetProperty("geometry", out var geo)) return null;

        var polygons = ReadPolygons(geo);
        if (polygons.Count == 0) return null;

        var (label, kind) = TypeOf(type);
        var (lowerText, lowerMeters) = ReadLimit(el, "lowerLimit");
        var (upperText, _) = ReadLimit(el, "upperLimit");
        string? icao = el.TryGetProperty("icaoClass", out var c) && c.ValueKind == JsonValueKind.Number
            ? c.GetInt32() switch { 0 => "A", 1 => "B", 2 => "C", 3 => "D", 4 => "E", 5 => "F", 6 => "G", _ => null }
            : null;

        return new Airspace(
            el.TryGetProperty("_id", out var id) ? id.GetString() ?? "" : Guid.NewGuid().ToString("N"),
            el.TryGetProperty("name", out var n) ? n.GetString() ?? label : label,
            label, kind, icao, lowerText, upperText, lowerMeters, polygons);
    }

    /// <summary>Alleen zones die laag beginnen (of verboden/beperkt/gevaarlijk/CTR/ATZ zijn) zijn relevant voor drones.</summary>
    public static bool IsRelevant(Airspace a) =>
        a.Kind is "prohibited" or "restricted" or "danger" or "ctr" or "atz"
            ? a.LowerMeters is null or <= RelevantBelowMeters * 3 // ook die met een iets hogere ondergrens tonen
            : a.LowerMeters is <= RelevantBelowMeters;

    private static List<IReadOnlyList<GeoPosition>> ReadPolygons(JsonElement geo)
    {
        var result = new List<IReadOnlyList<GeoPosition>>();
        string type = geo.TryGetProperty("type", out var gt) ? gt.GetString() ?? "" : "";
        if (!geo.TryGetProperty("coordinates", out var coords)) return result;

        void AddPolygon(JsonElement polygon)
        {
            // Alleen de buitenring (eerste ring); gaten zijn voor weergave niet nodig.
            var ring = polygon.EnumerateArray().FirstOrDefault();
            if (ring.ValueKind != JsonValueKind.Array) return;
            var pts = ring.EnumerateArray()
                .Where(p => p.ValueKind == JsonValueKind.Array && p.GetArrayLength() >= 2)
                .Select(p => new GeoPosition(Math.Round(p[1].GetDouble(), 6), Math.Round(p[0].GetDouble(), 6)))
                .ToList();
            if (pts.Count >= 3) result.Add(pts);
        }

        if (type == "Polygon") AddPolygon(coords);
        else if (type == "MultiPolygon") foreach (var poly in coords.EnumerateArray()) AddPolygon(poly);
        return result;
    }

    /// <summary>Hoogtegrens als tekst en (bij benadering) in meters. Units: 0 = m, 1 = ft, 6 = FL. Datum: 0 = GND, 1 = MSL, 2 = STD.</summary>
    private static (string Text, double? Meters) ReadLimit(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var lim) || lim.ValueKind != JsonValueKind.Object) return ("?", null);
        double value = lim.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        int unit = lim.TryGetProperty("unit", out var u) && u.ValueKind == JsonValueKind.Number ? u.GetInt32() : 1;
        int datum = lim.TryGetProperty("referenceDatum", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : 0;

        if (value == 0 && datum == 0) return ("GND", 0);
        string inv(double x) => x.ToString("0", CultureInfo.InvariantCulture);
        return unit switch
        {
            6 => ($"FL{value.ToString("000", CultureInfo.InvariantCulture)}", value * 100 * 0.3048),
            0 => ($"{inv(value)} m {DatumText(datum)}", value),
            _ => ($"{inv(value)} ft {DatumText(datum)}", value * 0.3048),
        };
    }

    private static string DatumText(int datum) => datum switch { 0 => "AGL", 1 => "MSL", _ => "STD" };
}
