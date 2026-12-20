using Spoor.Core.Geo;

namespace Spoor.App.Services;

/// <summary>
/// Kaarttegels op de telefoon voor één kaartlaag: elke bekeken tegel wordt bewaard,
/// en een heel zoekgebied kan vooraf worden opgeslagen, zodat de kaart zonder bereik werkt.
/// </summary>
public sealed class TileStore(string name, string root, string urlTemplate, int minZoom, int maxZoom)
{
    public const int MaxTilesPerDownload = 6000;

    private static readonly HttpClient Http = CreateClient();

    public string Name { get; } = name;
    public string Root { get; } = root;
    public string UrlTemplate { get; } = urlTemplate;
    public int MinZoom { get; } = minZoom;
    public int MaxZoom { get; } = maxZoom;

    public string PathFor(int z, int x, int y) => Path.Combine(Root, z.ToString(), x.ToString(), y + ".png");

    public string UrlFor(int z, int x, int y) =>
        UrlTemplate.Replace("{z}", z.ToString()).Replace("{x}", x.ToString()).Replace("{y}", y.ToString());

    public byte[]? Find(int z, int x, int y)
    {
        string path = PathFor(z, x, y);
        try { return File.Exists(path) ? File.ReadAllBytes(path) : null; }
        catch (IOException) { return null; }
    }

    public void Store(int z, int x, int y, byte[] data)
    {
        try
        {
            string path = PathFor(z, x, y);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException) { /* volle opslag: kaart werkt dan alleen online */ }
    }

    public void Remove(int z, int x, int y)
    {
        try { File.Delete(PathFor(z, x, y)); } catch (IOException) { }
    }

    public int CountMissing(GeoBounds bounds) =>
        WebMercatorTiles.TilesFor(bounds, MinZoom, MaxZoom).Count(t => !File.Exists(PathFor(t.Zoom, t.X, t.Y)));

    /// <summary>Download alle ontbrekende tegels in het gebied. Rapporteert (klaar, totaal); geeft het aantal mislukte terug.</summary>
    public async Task<int> DownloadAsync(GeoBounds bounds, IProgress<(int Done, int Total)> progress, CancellationToken ct)
    {
        var missing = WebMercatorTiles.TilesFor(bounds, MinZoom, MaxZoom)
            .Where(t => !File.Exists(PathFor(t.Zoom, t.X, t.Y)))
            .Take(MaxTilesPerDownload)
            .ToList();

        int done = 0, failed = 0;
        progress.Report((0, missing.Count));

        await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            async (t, token) =>
            {
                try
                {
                    var data = await Http.GetByteArrayAsync(UrlFor(t.Zoom, t.X, t.Y), token);
                    Store(t.Zoom, t.X, t.Y, data);
                }
                catch (HttpRequestException) { Interlocked.Increment(ref failed); }
                catch (TaskCanceledException) when (!token.IsCancellationRequested) { Interlocked.Increment(ref failed); }

                progress.Report((Interlocked.Increment(ref done), missing.Count));
            });

        return failed;
    }

    public long SizeBytes()
    {
        try
        {
            return Directory.Exists(Root)
                ? new DirectoryInfo(Root).EnumerateFiles("*.png", SearchOption.AllDirectories).Sum(f => f.Length)
                : 0;
        }
        catch (IOException) { return 0; }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SPOOR-SAR/0.1");
        return client;
    }
}

/// <summary>De kaartlagen van de app: PDOK-achtergrond en (met server) de dronezones van LVNL.</summary>
public sealed class OfflineMapService
{
    public const string BrtUrlTemplate =
        "https://service.pdok.nl/brt/achtergrondkaart/wmts/v2_0/standaard/EPSG:3857/{z}/{x}/{y}.png";

    private static string TilesRoot => Path.Combine(FileSystem.AppDataDirectory, "tiles");

    /// <summary>Topografische achtergrondkaart (PDOK BRT), direct bij PDOK.</summary>
    public TileStore Brt { get; } = new("Kaart", Path.Combine(TilesRoot, "pdok-brt"), BrtUrlTemplate, 12, 17);

    /// <summary>Dronezones via de SPOOR-server (die ze bij PDOK/LVNL ophaalt). Null zonder server.</summary>
    public TileStore? Drone(string? serverUrl) =>
        string.IsNullOrWhiteSpace(serverUrl)
            ? null
            : new("Dronezones", Path.Combine(TilesRoot, "drone"), serverUrl.TrimEnd('/') + "/tiles/drone/{z}/{x}/{y}.png", 12, 16);
}
