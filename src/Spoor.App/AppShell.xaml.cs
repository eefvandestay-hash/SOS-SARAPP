using Spoor.App.Views;

namespace Spoor.App;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        Routing.RegisterRoute(nameof(AssignmentDetailPage), typeof(AssignmentDetailPage));
        Routing.RegisterRoute(nameof(ClueReportPage), typeof(ClueReportPage));
        Routing.RegisterRoute(nameof(MapPage), typeof(MapPage));
        Routing.RegisterRoute(nameof(JoinPage), typeof(JoinPage));
        Routing.RegisterRoute(nameof(DebriefPage), typeof(DebriefPage));
        Routing.RegisterRoute(nameof(CheckPointsPage), typeof(CheckPointsPage));
    }
}
