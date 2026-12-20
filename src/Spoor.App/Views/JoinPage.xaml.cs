using Spoor.App.Services;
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
        DeepLinkService.Instance.JoinLinkReceived += OnJoinLink;
    }

    protected override void OnDisappearing()
    {
        DeepLinkService.Instance.JoinLinkReceived -= OnJoinLink;
        base.OnDisappearing();
    }

    // QR gescand terwijl dit scherm al open is.
    private async void OnJoinLink(object? sender, EventArgs e) => await _vm.ApplyPendingLinkAsync();

    // Terugknop (Android) doet niets: zonder aanmelden of demo is er niets te zien.
    protected override bool OnBackButtonPressed() => true;
}
