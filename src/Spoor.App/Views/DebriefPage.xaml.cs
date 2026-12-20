using Spoor.App.ViewModels;

namespace Spoor.App.Views;

public partial class DebriefPage : ContentPage
{
    public DebriefPage(DebriefViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
    }
}
