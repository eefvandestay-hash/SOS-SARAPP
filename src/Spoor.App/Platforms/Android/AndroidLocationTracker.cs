using Android.Content;
using Spoor.App.Services;
using Spoor.Core.Tracking;

namespace Spoor.App.Droid;

/// <summary>Start/stopt <see cref="LocationForegroundService"/> en geeft metingen door aan de app.</summary>
public sealed class AndroidLocationTracker : ILocationTracker
{
    public bool IsRunning { get; private set; }

    public event EventHandler<LocationSample>? LocationReceived;

    public Task StartAsync(string notificationText)
    {
        if (IsRunning) return Task.CompletedTask;

        LocationForegroundService.LocationReceived += Forward;

        var context = Platform.AppContext;
        var intent = new Intent(context, typeof(LocationForegroundService))
            .SetAction(LocationForegroundService.ActionStart)
            .PutExtra(LocationForegroundService.ExtraText, notificationText);
        context.StartForegroundService(intent);

        IsRunning = true;
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        if (!IsRunning) return Task.CompletedTask;

        LocationForegroundService.LocationReceived -= Forward;

        var context = Platform.AppContext;
        var intent = new Intent(context, typeof(LocationForegroundService))
            .SetAction(LocationForegroundService.ActionStop);
        context.StartService(intent);

        IsRunning = false;
        return Task.CompletedTask;
    }

    private void Forward(LocationSample sample) => LocationReceived?.Invoke(this, sample);
}
