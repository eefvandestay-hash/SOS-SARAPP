using System.Globalization;

namespace Spoor.Server.Services;

/// <summary>
/// Dronezones (LVNL, via PDOK-WMS) als kaarttegels en als zone-informatie bij een punt.
/// De server haalt tegels op bij PDOK, bewaart ze 7 dagen en geeft ze door aan dashboard en app.
/// Zo gebruikt iedereen dezelfde bron en kan de app ze offline bewaren.
/// Let op: tijdelijke beperkingen/NOTAMs zitten hier niet in; GoDrone blijft leidend.
/// </summary>
public sealed class DroneZoneService(ServerOptions options, IHttpClientFactory httpFactory, ILogger<DroneZoneService> logger)
{
    // De PDOK-dienst "drone-no-flyzones" bestaat niet meer (404); alleen actief als SPOOR_DRONE_WMS is ingesteld.
    public const string? DefaultWmsUrl = null;
    public const string DefaultLayers = "luchtvaartgebieden,landingsite";
    public const int MinZoom = 6;
    public const int MaxZoom = 18;

    private const double OriginShift = 20037508.342789244; // halve omtrek in EPSG:3857
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(7);

    private string? WmsUrl => string.IsNullOrWhiteSpace(options.DroneWmsUrl) ? DefaultWmsUrl : options.DroneWmsUrl.TrimEnd('?', '/');
    private string Layers => string.IsNullOrWhiteSpace(options.DroneWmsLayers) ? DefaultLayers : options.DroneWmsLayers;
    private string CacheRoot => Path.Combine(options.DataDirectory, "tiles", "drone");

    /// <summary>Rechthoek van een web-mercator-tegel in EPSG:3857-meters (minX, minY, maxX, maxY).</summary>
    public static (double MinX, double MinY, double MaxX, double MaxY) TileBounds(int z, int x, int y)
    {
        double size = 2 * OriginShift / (1 << z);
        double minX = -OriginShift + x * size;
        double maxY = OriginShift - y * size;
        return (minX, maxY - size, minX + size, maxY);
    }

    public static string GetMapUrl(string wmsUrl, string layers, int z, int x, int y)
    {
        var (minX, minY, maxX, maxY) = TileBounds(z, x, y);
        return $"{wmsUrl}?SERVICE=WMS&VERSION=1.3.0&REQUEST=GetMap&LAYERS={Uri.EscapeDataString(layers)}&STYLES=" +
               $"&CRS=EPSG:3857&BBOX={F(minX)},{F(minY)},{F(maxX)},{F(maxY)}" +
               "&WIDTH=256&HEIGHT=256&FORMAT=image/png&TRANSPARENT=TRUE";
    }

    /// <summary>Tegel ophalen (uit opslag of bij PDOK). Null als niets beschikbaar is.</summary>
    public async Task<byte[]?> GetTileAsync(int z, int x, int y, CancellationToken ct)
    {
        if (WmsUrl is not { } wms) return null;
        if (z is < MinZoom or > MaxZoom || x < 0 || y < 0 || x >= 1 << z || y >= 1 << z) return null;

        string path = Path.Combine(CacheRoot, z.ToString(), x.ToString(), y + ".png");
        var info = new FileInfo(path);
        if (info.Exists && DateTime.UtcNow - info.LastWriteTimeUtc < CacheLifetime)
            return await File.ReadAllBytesAsync(path, ct);

        try
        {
            using var http = httpFactory.CreateClient();
            http.Timeout = TimeSpan.FromSeconds(15);
            using var response = await http.GetAsync(GetMapUrl(wms, Layers, z, x, y), ct);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentType?.MediaType?.StartsWith("image/") != true)
                throw new InvalidOperationException($"Geen afbeelding van WMS ({response.Content.Headers.ContentType?.MediaType})");

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path + ".tmp", bytes, ct);
            File.Move(path + ".tmp", path, overwrite: true);
            return bytes;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Dronezone-tegel {Z}/{X}/{Y} niet op te halen bij {Wms}: {Message}", z, x, y, wms, ex.Message);
            // Liever een verouderde tegel dan niets (bijv. PDOK even onbereikbaar).
            return info.Exists ? await File.ReadAllBytesAsync(path, ct) : null;
        }
    }

    /// <summary>
    /// Welke zones liggen op dit punt? Geeft het GeoJSON-antwoord van de WMS (GetFeatureInfo) door.
    /// </summary>
    public async Task<string?> GetInfoAsync(double latitude, double longitude, CancellationToken ct)
    {
        if (WmsUrl is null) return null;
        // Klein kader (101×101 px van ~2,4 m) rond het punt, punt in het midden.
        double mx = longitude * OriginShift / 180.0;
        double my = Math.Log(Math.Tan((90 + latitude) * Math.PI / 360.0)) / (Math.PI / 180.0) * OriginShift / 180.0;
        const double half = 50 * 2.388657133911758; // 50 px op zoom 16
        string url = $"{WmsUrl}?SERVICE=WMS&VERSION=1.3.0&REQUEST=GetFeatureInfo&LAYERS={Uri.EscapeDataString(Layers)}" +
                     $"&QUERY_LAYERS={Uri.EscapeDataString(Layers)}&STYLES=&CRS=EPSG:3857" +
                     $"&BBOX={F(mx - half)},{F(my - half)},{F(mx + half)},{F(my + half)}" +
                     "&WIDTH=101&HEIGHT=101&I=50&J=50&INFO_FORMAT=application/json&FEATURE_COUNT=10";
        try
        {
            using var http = httpFactory.CreateClient();
            http.Timeout = TimeSpan.FromSeconds(10);
            return await http.GetStringAsync(url, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Zone-informatie niet op te halen");
            return null;
        }
    }

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
