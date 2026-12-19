namespace Spoor.App;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Light; // Donkere modus volgt later; nu één goed leesbaar thema.
    }

    protected override Window CreateWindow(IActivationState? activationState) => new(new AppShell());
}
