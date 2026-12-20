using Spoor.Core.Geo;
using Spoor.Core.Sync;

namespace Spoor.Server.Services;

/// <summary>
/// Officiële UAS-geozones (zoneringsbestand van IenW in ED-318-formaat). Het bestand staat in
/// data/geozones-ed318.json en kan vanuit het dashboard worden vervangen door een nieuwe versie.
/// </summary>
public sealed class GeoZoneService(ServerOptions options, TimeProvider time, ILogger<GeoZoneService> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private GeoZoneSet? _set;
    private bool _loaded;

    public string FilePath => Path.Combine(options.DataDirectory, "geozones-ed318.json");

    public async Task<GeoZoneSet?> GetAsync()
    {
        if (_loaded) return _set;
        await _gate.WaitAsync();
        try
        {
            if (_loaded) return _set;
            if (File.Exists(FilePath))
            {
                try
                {
                    _set = Ed318.Parse(await File.ReadAllTextAsync(FilePath), File.GetLastWriteTimeUtc(FilePath));
                    logger.LogInformation("Dronezones geladen: {Count} zones (geldig vanaf {From:d})", _set.Zones.Count, _set.ValidFrom);
                }
                catch (Exception ex)
                {
                    logger.LogWarning("Zoneringsbestand {File} onleesbaar: {Message}", FilePath, ex.Message);
                }
            }
            else
            {
                logger.LogWarning("Geen zoneringsbestand. Upload het ED-318-bestand van IenW via het dashboard (of zet het in {File}).", FilePath);
            }
            _loaded = true;
            return _set;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Nieuw zoneringsbestand: eerst controleren, pas daarna het oude vervangen.</summary>
    public async Task<GeoZoneSet> ReplaceAsync(string json)
    {
        var set = Ed318.Parse(json, time.GetUtcNow()); // gooit FormatException bij een verkeerd bestand
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(options.DataDirectory);
            await File.WriteAllTextAsync(FilePath + ".tmp", json);
            File.Move(FilePath + ".tmp", FilePath, overwrite: true);
            _set = set;
            _loaded = true;
            logger.LogInformation("Nieuw zoneringsbestand: {Count} zones (geldig vanaf {From:d})", set.Zones.Count, set.ValidFrom);
            return set;
        }
        finally
        {
            _gate.Release();
        }
    }

    public static object Summary(GeoZoneSet? set) => set is null
        ? new { available = false }
        : new
        {
            available = true,
            set.Name,
            set.Provider,
            set.ValidFrom,
            set.ValidTo,
            set.Issued,
            set.ImportedAt,
            count = set.Zones.Count,
            prohibited = set.Zones.Count(z => z.Kind == "prohibited"),
            authorization = set.Zones.Count(z => z.Kind == "authorization"),
        };
}
