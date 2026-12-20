using Spoor.App.ViewModels;

namespace Spoor.App.Views;

public partial class JoinPage : ContentPage
{
    private readonly JoinViewModel _vm;

    public JoinPage(JoinViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _vm.Load();
    }

    // Terugknop (Android) doet niets: zonder aanmelden of demo is er niets te zien.
    protected override bool OnBackButtonPressed() => true;
}
