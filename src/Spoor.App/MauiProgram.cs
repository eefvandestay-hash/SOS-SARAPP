using Microsoft.Extensions.Logging;
using SkiaSharp.Views.Maui.Controls.Hosting;
using Spoor.App.Data;
using Spoor.App.Services;
using Spoor.App.ViewModels;
using Spoor.App.Views;

namespace Spoor.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>().UseSkiaSharp(); // SkiaSharp is nodig voor de kaart (Mapsui)

        // Opslag
        builder.Services.AddSingleton(_ =>
            new LocalDatabase(Path.Combine(FileSystem.AppDataDirectory, "spoor.db3")));
        builder.Services.AddSingleton<EntityStore>();
        builder.Services.AddSingleton<TrackPointStore>();
        builder.Services.AddSingleton<SqliteSyncLocalStore>();

        // Diensten
        builder.Services.AddSingleton<AppSession>();
        builder.Services.AddSingleton<DemoSeeder>();
        builder.Services.AddSingleton<TrackRecorder>();
        builder.Services.AddSingleton<MediaStore>();
        builder.Services.AddSingleton<ClueService>();
        builder.Services.AddSingleton<OfflineMapService>();
        builder.Services.AddSingleton<SyncEngine>();
#if ANDROID
        builder.Services.AddSingleton<ILocationTracker, Spoor.App.Droid.AndroidLocationTracker>();
#elif IOS
        builder.Services.AddSingleton<ILocationTracker, Spoor.App.Apple.IosLocationTracker>();
#endif

        // Schermen
        builder.Services.AddTransient<AssignmentsViewModel>();
        builder.Services.AddTransient<AssignmentsPage>();
        builder.Services.AddTransient<AssignmentDetailViewModel>();
        builder.Services.AddTransient<AssignmentDetailPage>();
        builder.Services.AddTransient<ClueReportViewModel>();
        builder.Services.AddTransient<ClueReportPage>();
        builder.Services.AddTransient<MapPage>();
        builder.Services.AddTransient<JoinViewModel>();
        builder.Services.AddTransient<JoinPage>();

#if DEBUG
        builder.Logging.AddDebug();
#endif
        return builder.Build();
    }
}
