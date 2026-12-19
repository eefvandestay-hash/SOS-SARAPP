using Spoor.Core.Geo;

namespace Spoor.App.Services;

/// <summary>
/// PDOK-achtergrondkaart (BRT) met eigen tegelopslag op de telefoon. Elke bekeken tegel wordt bewaard,
/// en een heel zoekgebied kan vooraf worden opgeslagen, zodat de kaart zonder bereik werkt.
/// </summary>
public sealed class OfflineMapService
{
    public const string UrlTemplate =
        "https://service.pdok.nl/brt/achtergrondkaart/wmts/v2_0/standaard/EPSG:3857/{z}/{x}/{y}.png";

    public const int MinZoom = 12;
    public const int MaxZoom = 17;
    public const int MaxTilesPerDownload = 6000;

    private static readonly HttpClient Http = CreateClient();

    public static string Root => Path.Combine(FileSystem.AppDataDirectory, "tiles", "pdok-brt");

    public static string PathFor(int z, int x, int y) =>
        Path.Combine(Root, z.ToString(), x.ToString(), y + ".png");

    public static string UrlFor(int z, int x, int y) =>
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

    /// <summary>Download alle ontbrekende tegels in het gebied. Rapporteert (klaar, totaal).</summary>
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

    public static long CacheSizeBytes()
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
