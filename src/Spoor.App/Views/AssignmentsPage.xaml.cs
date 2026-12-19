using Spoor.App.ViewModels;

namespace Spoor.App.Views;

public partial class AssignmentsPage : ContentPage
{
    private readonly AssignmentsViewModel _vm;

    public AssignmentsPage(AssignmentsViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _vm.LoadCommand.ExecuteAsync(null);
    }
}
