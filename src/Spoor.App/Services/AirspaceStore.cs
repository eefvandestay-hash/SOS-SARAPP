using Spoor.Core.Sync;

namespace Spoor.App.Services;

/// <summary>
/// Luchtruimzones (openAIP, via de SPOOR-server) op de telefoon. Wordt opgehaald als er verbinding is
/// en als bestand bewaard, zodat dronepiloten het ook zonder bereik zien.
/// </summary>
public sealed class AirspaceStore(AppSession session)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static string FilePath => Path.Combine(FileSystem.AppDataDirectory, "airspaces.json");

    private AirspaceSet? _loaded;

    /// <summary>Laatst bekende zones: eerst van de server (als dat lukt), anders het bewaarde bestand.</summary>
    public async Task<AirspaceSet?> GetAsync(bool preferFresh = false)
    {
        if (_loaded is not null && !preferFresh) return _loaded;

        if (session.IsJoined)
        {
            try
            {
                string json = await Http.GetStringAsync(session.ServerUrl.TrimEnd('/') + "/api/airspaces");
                _loaded = SpoorJson.Deserialize<AirspaceSet>(json);
                await File.WriteAllTextAsync(FilePath, json);
                return _loaded;
            }
            catch (Exception)
            {
                // Geen verbinding of geen sleutel op de server: bewaarde versie gebruiken.
            }
        }

        try
        {
            if (File.Exists(FilePath)) _loaded = SpoorJson.Deserialize<AirspaceSet>(await File.ReadAllTextAsync(FilePath));
        }
        catch (Exception) { _loaded = null; }
        return _loaded;
    }
}
