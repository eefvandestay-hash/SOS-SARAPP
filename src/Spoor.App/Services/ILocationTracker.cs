using Spoor.Core.Tracking;

namespace Spoor.App.Services;

/// <summary>
/// Platformspecifieke GPS-bron die blijft doorlopen als het scherm uit staat of de app op de achtergrond is.
/// Android: foreground service met melding. iOS: achtergrondlocatie (blauwe balk/pil).
/// </summary>
public interface ILocationTracker
{
    bool IsRunning { get; }

    /// <summary>Elke ruwe meting (ongefilterd). Kan op elke thread binnenkomen.</summary>
    event EventHandler<LocationSample>? LocationReceived;

    /// <param name="notificationText">Tekst in de Android-melding, bijv. "OPD-03 · sector B1".</param>
    Task StartAsync(string notificationText);

    Task StopAsync();
}
