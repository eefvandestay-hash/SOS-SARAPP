using Spoor.Core.Geo;
using Spoor.Core.Sync;

namespace Spoor.App.Services;

/// <summary>
/// Officiële dronezones (zoneringsbestand IenW, via de SPOOR-server) op de telefoon.
/// Opgehaald als er verbinding is en als bestand bewaard voor gebruik zonder bereik.
/// </summary>
public sealed class GeoZoneStore(AppSession session)
{
    private static readonly HttpClient Http = CreateClient();
    private static string FilePath => Path.Combine(FileSystem.AppDataDirectory, "geozones.json");

    private GeoZoneSet? _loaded;

    public async Task<GeoZoneSet?> GetAsync(bool preferFresh = false)
    {
        if (_loaded is not null && !preferFresh) return _loaded;

        if (session.IsJoined)
        {
            try
            {
                string json = await Http.GetStringAsync(session.ServerUrl.TrimEnd('/') + "/api/geozones");
                _loaded = SpoorJson.Deserialize<GeoZoneSet>(json);
                await File.WriteAllTextAsync(FilePath, json);
                return _loaded;
            }
            catch (Exception)
            {
                // Geen verbinding of nog geen bestand op de server: bewaarde versie gebruiken.
            }
        }

        try
        {
            if (File.Exists(FilePath)) _loaded = SpoorJson.Deserialize<GeoZoneSet>(await File.ReadAllTextAsync(FilePath));
        }
        catch (Exception) { _loaded = null; }
        return _loaded;
    }

    private static HttpClient CreateClient()
    {
        // Het zonebestand is groot; de server comprimeert, de telefoon pakt automatisch uit.
        var handler = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
    }
}
