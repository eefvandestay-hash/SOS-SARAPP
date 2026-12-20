using Spoor.App.Data;
using Spoor.App.Services;
using Spoor.Core.Domain;
using Spoor.Core.Geo;

namespace Spoor.App.Views;

/// <summary>
/// Te controleren punten (kleurtreffers uit Kleurscan) voor mijn team: dichtstbij eerst,
/// met afstand en richting. Per punt: Onderweg · Niets gevonden · Waarneming · Kaart.
/// In code opgebouwd; de lijst wordt bij elke wijziging opnieuw getekend (het zijn er weinig).
/// </summary>
public sealed class CheckPointsPage : ContentPage
{
    private readonly EntityStore _store;
    private readonly AppSession _session;
    private readonly CheckPointTasks _tasks;
    private readonly TrackRecorder _recorder;
    private readonly SyncEngine _sync;

    private readonly VerticalStackLayout _list = new() { Padding = new Thickness(12), Spacing = 10 };
    private readonly Switch _showUnassigned = new() { VerticalOptions = LayoutOptions.Center };
    private readonly Label _header = new() { FontSize = 13, TextColor = Color.FromArgb("#6B7280") };
    private IDispatcherTimer? _timer;
    private GeoPosition? _me;
    private bool _loading;

    public CheckPointsPage(EntityStore store, AppSession session, CheckPointTasks tasks, TrackRecorder recorder, SyncEngine sync)
    {
        _store = store;
        _session = session;
        _tasks = tasks;
        _recorder = recorder;
        _sync = sync;
        Title = "Te controleren punten";

        ToolbarItems.Add(new ToolbarItem("Vernieuwen", null, async () =>
        {
            _ = _sync.SyncNowAsync();
            await LoadAsync(requestFix: true);
        }));

        _showUnassigned.Toggled += async (_, _) => await LoadAsync(requestFix: false);

        var filter = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            Padding = new Thickness(12, 8, 12, 0),
        };
        filter.Add(new Label { Text = "Ook punten zonder team tonen", VerticalOptions = LayoutOptions.Center }, 0);
        filter.Add(_showUnassigned, 1);

        var top = new VerticalStackLayout { Children = { filter, new ContentView { Padding = new Thickness(12, 0), Content = _header } } };
        var grid = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        grid.Add(top, 0, 0);
        grid.Add(new ScrollView { Content = _list }, 0, 1);
        Content = grid;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _sync.DataPulled += OnDataPulled;
        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(15); // afstand/richting bijwerken tijdens het lopen
        _timer.Tick += async (_, _) => await LoadAsync(requestFix: false);
        _timer.Start();
        await LoadAsync(requestFix: true);
    }

    protected override void OnDisappearing()
    {
        _sync.DataPulled -= OnDataPulled;
        _timer?.Stop();
        base.OnDisappearing();
    }

    private void OnDataPulled(object? sender, EventArgs e) =>
        MainThread.BeginInvokeOnMainThread(async () => await LoadAsync(requestFix: false));

    private async Task LoadAsync(bool requestFix)
    {
        if (_loading || _session.ActiveOperationId is not { } opId) return;
        _loading = true;
        try
        {
            await UpdatePositionAsync(requestFix);
            var items = await _tasks.ForMeAsync(opId, _me, _showUnassigned.IsToggled);
            int todo = items.Count(c => !CheckPointTasks.IsDone(c));
            _header.Text = items.Count == 0 ? "" :
                $"{todo} nog te controleren" + (_me is null ? " · geen GPS-positie, afstand onbekend" : " · dichtstbij eerst");

            _list.Children.Clear();
            if (items.Count == 0)
            {
                _list.Children.Add(new Label
                {
                    Text = "Geen punten voor jouw team.\n\nAls de commandopost kleurtreffers uit dronebeelden (Kleurscan) doorzet naar jouw team, verschijnen ze hier met afstand en richting.",
                    HorizontalTextAlignment = TextAlignment.Center,
                    TextColor = Color.FromArgb("#6B7280"),
                    Margin = new Thickness(12, 40),
                });
                return;
            }
            foreach (var cp in items) _list.Children.Add(Card(cp));
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task UpdatePositionAsync(bool requestFix)
    {
        if (_recorder.LastSample is { } s && DateTimeOffset.UtcNow - s.Timestamp < TimeSpan.FromMinutes(2))
        {
            _me = s.ToPosition();
            return;
        }
        if (!requestFix) return;
        try
        {
            var loc = await Geolocation.Default.GetLastKnownLocationAsync()
                      ?? await Geolocation.Default.GetLocationAsync(new GeolocationRequest(GeolocationAccuracy.Medium, TimeSpan.FromSeconds(10)));
            if (loc is not null) _me = new GeoPosition(loc.Latitude, loc.Longitude, null, loc.Accuracy);
        }
        catch (Exception) { /* geen locatie: lijst werkt zonder afstand */ }
    }

    // ---------- Kaartje per punt ----------

    private View Card(CheckPoint cp)
    {
        bool done = CheckPointTasks.IsDone(cp);
        var swatch = new BoxView
        {
            Color = cp.MatchedColourHex is { Length: 7 } hex ? Color.FromArgb(hex) : Colors.LightGray,
            WidthRequest = 44,
            HeightRequest = 44,
            CornerRadius = 6,
            VerticalOptions = LayoutOptions.Start,
        };

        var status = new Border
        {
            BackgroundColor = Color.FromArgb(CheckPointTasks.StatusColourHex(cp.Status)),
            Padding = new Thickness(10, 3),
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 20 },
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            Content = new Label { Text = CheckPointTasks.StatusText(cp.Status), TextColor = Colors.White, FontSize = 13, FontAttributes = FontAttributes.Bold },
        };

        string distance = CheckPointTasks.DistanceText(_me, cp.Position);
        var details = new List<string>();
        if (distance.Length > 0) details.Add(distance);
        if (cp.MatchScore is { } score) details.Add($"zekerheid {score * 100:0}%");
        if (cp.AssignedTeamId is null) details.Add("nog geen team");

        var text = new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                new Label { Text = cp.Code, FontSize = 18, FontAttributes = FontAttributes.Bold },
                new Label { Text = string.Join(" · ", details), FontSize = 15, FontAttributes = distance.Length > 0 ? FontAttributes.Bold : FontAttributes.None },
            },
        };
        if (!string.IsNullOrWhiteSpace(cp.Description))
            text.Children.Add(new Label { Text = cp.Description, FontSize = 13, TextColor = Color.FromArgb("#6B7280") });
        if (done && cp.CheckedAt is { } at)
            text.Children.Add(new Label
            {
                Text = $"Gecontroleerd om {at.ToLocalTime():HH:mm}" + (cp.ResultNotes is { } n ? $" – {n}" : ""),
                FontSize = 13,
                TextColor = Color.FromArgb("#6B7280"),
            });

        var head = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 10,
        };
        head.Add(swatch, 0);
        head.Add(text, 1);
        head.Add(status, 2);

        var buttons = new Grid { ColumnSpacing = 8 };
        void AddButton(string label, string colour, Func<Task> action)
        {
            var b = new Button
            {
                Text = label,
                BackgroundColor = Color.FromArgb(colour),
                TextColor = Colors.White,
                FontSize = 14,
                Padding = new Thickness(4, 8),
                LineBreakMode = LineBreakMode.WordWrap,
            };
            b.Clicked += async (_, _) => await action();
            buttons.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            buttons.Add(b, buttons.ColumnDefinitions.Count - 1);
        }

        if (!done)
        {
            if (cp.Status is CheckPointStatus.Open or CheckPointStatus.Assigned)
                AddButton("Onderweg", "#1E88E5", () => SetAsync(cp, CheckPointStatus.EnRoute));
            AddButton("Niets gevonden", "#2E7D32", () => NothingFoundAsync(cp));
            AddButton("Waarneming", "#C62828", () => Shell.Current.GoToAsync($"{nameof(ClueReportPage)}?checkPointId={cp.Id}"));
        }
        AddButton("Kaart", "#1B1F24", () => Shell.Current.GoToAsync($"{nameof(MapPage)}?checkPointId={cp.Id}"));

        return new Border
        {
            Padding = new Thickness(12),
            Opacity = done ? 0.7 : 1,
            Content = new VerticalStackLayout { Spacing = 10, Children = { head, buttons } },
        };
    }

    private async Task SetAsync(CheckPoint cp, CheckPointStatus status, string? notes = null)
    {
        await _tasks.SetStatusAsync(cp, status, notes);
        _ = _sync.SyncNowAsync();
        await LoadAsync(requestFix: false);
    }

    private async Task NothingFoundAsync(CheckPoint cp)
    {
        string? notes = await DisplayPromptAsync(
            $"{cp.Code}: niets gevonden",
            "Wat was het? (optioneel, bijv. \"rode jerrycan\", \"bloeiende struik\")",
            "Opslaan", "Annuleren", placeholder: "Toelichting", maxLength: 200);
        if (notes is null) return; // geannuleerd
        await SetAsync(cp, CheckPointStatus.CheckedNothing, notes);
    }
}
