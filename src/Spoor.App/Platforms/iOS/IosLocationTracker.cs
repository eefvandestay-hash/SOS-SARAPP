using CoreLocation;
using Foundation;
using Spoor.App.Services;
using Spoor.Core.Tracking;

namespace Spoor.App.Apple;

/// <summary>
/// GPS via CLLocationManager met achtergrondlocatie. Werkt met toestemming "Bij gebruik van app":
/// zolang de opname loopt toont iOS de blauwe locatie-indicator en blijft de app punten ontvangen.
/// Vereist UIBackgroundModes = location in Info.plist.
/// </summary>
public sealed class IosLocationTracker : ILocationTracker
{
    private CLLocationManager? _manager;

    public bool IsRunning { get; private set; }

    public event EventHandler<LocationSample>? LocationReceived;

    public Task StartAsync(string notificationText)
    {
        if (IsRunning) return Task.CompletedTask;

        // CLLocationManager moet op de hoofdthread gemaakt worden.
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _manager = new CLLocationManager
            {
                DesiredAccuracy = CLLocation.AccuracyBest,
                DistanceFilter = -1, // kCLDistanceFilterNone: alles doorgeven, filteren doet TrackPointFilter
                ActivityType = CLActivityType.Fitness,
                PausesLocationUpdatesAutomatically = false,
                AllowsBackgroundLocationUpdates = true,
                ShowsBackgroundLocationIndicator = true,
            };
            _manager.LocationsUpdated += OnLocationsUpdated;
            _manager.StartUpdatingLocation();
        });

        IsRunning = true;
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        if (!IsRunning) return Task.CompletedTask;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_manager is null) return;
            _manager.StopUpdatingLocation();
            _manager.LocationsUpdated -= OnLocationsUpdated;
            _manager.AllowsBackgroundLocationUpdates = false;
            _manager.Dispose();
            _manager = null;
        });

        IsRunning = false;
        return Task.CompletedTask;
    }

    private void OnLocationsUpdated(object? sender, CLLocationsUpdatedEventArgs e)
    {
        foreach (var l in e.Locations)
        {
            var utc = DateTime.SpecifyKind((DateTime)l.Timestamp, DateTimeKind.Utc);
            LocationReceived?.Invoke(this, new LocationSample(
                new DateTimeOffset(utc),
                l.Coordinate.Latitude,
                l.Coordinate.Longitude,
                l.VerticalAccuracy >= 0 ? l.Altitude : null,
                l.HorizontalAccuracy >= 0 ? l.HorizontalAccuracy : null,
                l.Speed >= 0 ? l.Speed : null,
                l.Course >= 0 ? l.Course : null));
        }
    }
}
