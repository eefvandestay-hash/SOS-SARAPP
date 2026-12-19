using Spoor.App.ViewModels;

namespace Spoor.App.Views;

public partial class AssignmentDetailPage : ContentPage
{
    private readonly AssignmentDetailViewModel _vm;

    public AssignmentDetailPage(AssignmentDetailViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _vm.Activate();
    }

    protected override void OnDisappearing()
    {
        _vm.Deactivate();
        base.OnDisappearing();
    }
}
