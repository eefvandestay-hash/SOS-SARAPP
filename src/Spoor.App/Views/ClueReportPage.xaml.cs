using Spoor.App.ViewModels;

namespace Spoor.App.Views;

public partial class ClueReportPage : ContentPage
{
    private readonly ClueReportViewModel _vm;

    public ClueReportPage(ClueReportViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
    }

    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        base.OnNavigatedFrom(args);
        // Alleen bij terug (pagina van de stack af); niet als de camera even het scherm overneemt.
        if (args.NavigationType == NavigationType.Pop)
            _vm.DiscardIfUnsaved();
    }
}
