using Android.App;
using Android.Content;
using Android.Content.PM;

namespace Spoor.App;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, Exported = true,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode
                         | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
// Aanmeldlink vanaf de QR-pagina: spoor://join?server=…&code=…
[IntentFilter(new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "spoor", DataHost = "join")]
public class MainActivity : MauiAppCompatActivity
{
}
