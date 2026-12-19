using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Locations;
using Android.OS;
using Android.Runtime;
using Spoor.Core.Tracking;
using AndroidLocation = Android.Locations.Location;

namespace Spoor.App.Droid;

/// <summary>
/// Foreground service die GPS blijft ontvangen met het scherm uit of de app op de achtergrond.
/// Android toont zolang een vaste melding; dat is verplicht en ook duidelijk voor de zoeker.
/// Gebruikt de GPS-provider rechtstreeks: werkt zonder Google Play-services en zonder mobiel bereik.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeLocation)]
public sealed class LocationForegroundService : Service, ILocationListener
{
    public const string ActionStart = "nl.sosdroneteam.spoor.TRACK_START";
    public const string ActionStop = "nl.sosdroneteam.spoor.TRACK_STOP";
    public const string ExtraText = "text";

    private const string ChannelId = "spoor_tracking";
    private const int NotificationId = 4201;
    private const long MinTimeMs = 1000;

    /// <summary>Elke ruwe meting. Statisch: de service draait in hetzelfde proces als de app.</summary>
    public static event Action<LocationSample>? LocationReceived;

    private LocationManager? _locationManager;
    private PowerManager.WakeLock? _wakeLock;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionStop)
        {
            StopTracking();
            StopForeground(StopForegroundFlags.Remove);
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        var text = intent?.GetStringExtra(ExtraText) ?? "GPS-track actief";
        var notification = BuildNotification(text);

        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            StartForeground(NotificationId, notification, ForegroundService.TypeLocation);
        else
            StartForeground(NotificationId, notification);

        StartTracking();
        return StartCommandResult.Sticky;
    }

    public override void OnDestroy()
    {
        StopTracking();
        base.OnDestroy();
    }

    private void StartTracking()
    {
        if (_locationManager is not null) return;

        _locationManager = (LocationManager?)GetSystemService(LocationService);
        if (_locationManager is null) return;

        var power = (PowerManager?)GetSystemService(PowerService);
        _wakeLock = power?.NewWakeLock(WakeLockFlags.Partial, "spoor:tracking");
        _wakeLock?.Acquire();

        try
        {
            _locationManager.RequestLocationUpdates(LocationManager.GpsProvider, MinTimeMs, 0f, this, Looper.MainLooper);
        }
        catch (Java.Lang.SecurityException)
        {
            // Toestemming ingetrokken terwijl de service liep; het scherm meldt "Geen GPS-signaal".
        }
    }

    private void StopTracking()
    {
        _locationManager?.RemoveUpdates(this);
        _locationManager = null;

        if (_wakeLock?.IsHeld == true) _wakeLock.Release();
        _wakeLock = null;
    }

    private Notification BuildNotification(string text)
    {
        var manager = (NotificationManager?)GetSystemService(NotificationService);
        manager?.CreateNotificationChannel(
            new NotificationChannel(ChannelId, "Zoektracking", NotificationImportance.Low)
            {
                Description = "Toont dat SPOOR je zoekroute vastlegt",
            });

        var openApp = new Intent(this, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop);
        var pending = PendingIntent.GetActivity(this, 0, openApp,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

        return new Notification.Builder(this, ChannelId)
            .SetContentTitle("SPOOR – zoekactie")
            .SetContentText(text)
            .SetSmallIcon(Resource.Mipmap.appicon)
            .SetOngoing(true)
            .SetContentIntent(pending)
            .Build();
    }

    // ---------- ILocationListener ----------

    public void OnLocationChanged(AndroidLocation location)
    {
        var sample = new LocationSample(
            DateTimeOffset.FromUnixTimeMilliseconds(location.Time),
            location.Latitude,
            location.Longitude,
            location.HasAltitude ? location.Altitude : null,
            location.HasAccuracy ? location.Accuracy : null,
            location.HasSpeed ? location.Speed : null,
            location.HasBearing ? location.Bearing : null);

        LocationReceived?.Invoke(sample);
    }

    public void OnProviderDisabled(string provider) { }

    public void OnProviderEnabled(string provider) { }

    public void OnStatusChanged(string? provider, [GeneratedEnum] Availability status, Bundle? extras) { }
}
