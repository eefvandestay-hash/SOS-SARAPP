using BruTile.Predefined;
using BruTile.Web;
using Mapsui;
using Mapsui.Layers;
using Mapsui.Nts;
using Mapsui.Projections;
using Mapsui.Tiling.Layers;
using Mapsui.UI.Maui;
using Spoor.App.Data;
using Spoor.App.Mapping;
using Spoor.App.Services;
using Spoor.Core.Domain;
using Spoor.Core.Geo;
using Airspace = Spoor.Core.Sync.Airspace;
using LabelStyle = Mapsui.Styles.LabelStyle;
using MBrush = Mapsui.Styles.Brush;
using MColor = Mapsui.Styles.Color;
using MOffset = Mapsui.Styles.Offset;
using MPen = Mapsui.Styles.Pen;
using NtsCoordinate = NetTopologySuite.Geometries.Coordinate;
using NtsLinearRing = NetTopologySuite.Geometries.LinearRing;
using NtsLineString = NetTopologySuite.Geometries.LineString;
using NtsPolygon = NetTopologySuite.Geometries.Polygon;
using SymbolStyle = Mapsui.Styles.SymbolStyle;
using VectorStyle = Mapsui.Styles.VectorStyle;

namespace Spoor.App.Views;

/// <summary>
/// Kaart met PDOK-achtergrond, sectoren, eigen track(s), waarnemingen en eigen positie.
/// Opgebouwd in code (geen XAML) om de Mapsui-koppeling overzichtelijk te houden.
/// </summary>
public sealed class MapPage : ContentPage, IQueryAttributable
{
    private static readonly MColor Orange = new(245, 124, 0);
    private static readonly MColor Grey = new(107, 114, 128);
    private static readonly MColor Blue = new(30, 136, 229);
    private static readonly MColor Red = new(198, 40, 40);
    private static readonly MColor White = new(255, 255, 255);
    private static readonly MColor Dark = new(27, 31, 36);

    private readonly EntityStore _store;
    private readonly TrackPointStore _points;
    private readonly TrackRecorder _recorder;
    private readonly AppSession _session;
    private readonly OfflineMapService _offline;
    private readonly AirspaceStore _airspaces;
    private readonly GeoZoneStore _geozones;
    private readonly MemoryLayer _airspaceLayer = new("Luchtruim") { Style = null, Enabled = false };
    private bool _airspacesShown;

    private readonly MapControl _mapControl = new();
    private readonly Mapsui.Map _map = new();
    private readonly MemoryLayer _segmentLayer = new("Sectoren") { Style = null };
    private readonly MemoryLayer _trackLayer = new("Tracks") { Style = null };
    private readonly MemoryLayer _clueLayer = new("Waarnemingen") { Style = null };
    private readonly MemoryLayer _meLayer = new("Ik") { Style = null };
    private readonly MemoryLayer _checkPointLayer = new("Controlepunten") { Style = null };
    private GeoZoneSet? _shownZones;
    private Guid? _focusCheckPointId;
    private readonly Label _crosshair;
    private readonly Button _zoneInfoButton;

    private readonly Label _status = new() { FontSize = 13, TextColor = Colors.White };
    private readonly Border _statusBorder;
    private readonly Button _downloadButton;

    private Guid? _assignmentId;
    private Guid _operationId;
    private GeoBounds? _areaBounds;
    private MRect? _homeBox;
    private bool _zoomPending;
    private GeoPosition? _me;
    private bool _refreshingTrack;
    private CancellationTokenSource? _downloadCts;

    public MapPage(EntityStore store, TrackPointStore points, TrackRecorder recorder, AppSession session, OfflineMapService offline,
        AirspaceStore airspaces, GeoZoneStore geozones)
    {
        _store = store;
        _points = points;
        _recorder = recorder;
        _session = session;
        _offline = offline;
        Title = "Kaart";

        var source = new HttpTileSource(new GlobalSphericalMercator(), offline.Brt.UrlTemplate,
            name: "PDOK BRT", persistentCache: new FolderTileCache(offline.Brt));
        var tiles = new TileLayer(source) { Name = "PDOK" };
        _map.Layers.Add(tiles);

        // Luchtruim voor dronepiloten (openAIP via de SPOOR-server), standaard uit.
        _airspaces = airspaces;
        _geozones = geozones;
        _map.Layers.Add(_airspaceLayer);

        _map.Layers.Add(_segmentLayer);
        _map.Layers.Add(_trackLayer);
        _map.Layers.Add(_clueLayer);
        _map.Layers.Add(_checkPointLayer);
        _map.Layers.Add(_meLayer);
        _map.Navigator.RotationLock = true;
        _mapControl.Map = _map;

        var meButton = MakeButton("Ik", (_, _) => CenterOnMe());
        var areaButton = MakeButton("Sector", (_, _) => ZoomToArea());
        var droneButton = MakeButton("Drone", (_, _) => ToggleDroneZones());
        _downloadButton = MakeButton("Offline", async (_, _) => await DownloadAsync());

        var buttons = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star),
            },
            ColumnSpacing = 8,
        };
        buttons.Add(meButton, 0);
        buttons.Add(areaButton, 1);
        buttons.Add(droneButton, 2);
        buttons.Add(_downloadButton, 3);

        // Zone-info: kaart schuiven tot het kruisje op de plek staat, dan "Wat geldt hier?".
        _zoneInfoButton = MakeButton("Wat geldt hier?", async (_, _) => await ShowZonesAtCrosshairAsync());
        _zoneInfoButton.BackgroundColor = Color.FromArgb("#D50000");
        _zoneInfoButton.IsVisible = false;
        _crosshair = new Label
        {
            Text = "✛",
            FontSize = 40,
            TextColor = Color.FromArgb("#D50000"),
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true,
            IsVisible = false,
        };

        _statusBorder = new Border
        {
            BackgroundColor = Color.FromArgb("#CC1B1F24"),
            Padding = new Thickness(10, 6),
            IsVisible = false,
            Content = _status,
        };

        var overlay = new VerticalStackLayout
        {
            Padding = new Thickness(12),
            Spacing = 8,
            VerticalOptions = LayoutOptions.End,
            Children = { _statusBorder, _zoneInfoButton, buttons },
        };

        var attribution = new Label
        {
            Text = "© Kadaster / PDOK",
            FontSize = 11,
            TextColor = Color.FromArgb("#1B1F24"),
            BackgroundColor = Color.FromArgb("#B3FFFFFF"),
            Padding = new Thickness(4, 1),
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(0, 4, 4, 0),
        };

        Content = new Grid { Children = { _mapControl, _crosshair, attribution, overlay } };
    }

    // ---------- Navigatie ----------

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("assignmentId", out var raw) && Guid.TryParse(raw?.ToString(), out var id))
            _assignmentId = id;
        if (query.TryGetValue("checkPointId", out var cpRaw) && Guid.TryParse(cpRaw?.ToString(), out var cpId))
            _focusCheckPointId = cpId;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _recorder.StatsChanged += OnStatsChanged;
        await LoadAsync();
    }

    protected override void OnDisappearing()
    {
        _recorder.StatsChanged -= OnStatsChanged;
        base.OnDisappearing();
    }

    // ---------- Data laden ----------

    private async Task LoadAsync()
    {
        Assignment? assignment = _assignmentId is { } aid ? await _store.GetAsync<Assignment>(aid) : null;
        _operationId = assignment?.OperationId ?? _session.ActiveOperationId ?? Guid.Empty;
        if (_operationId == Guid.Empty) return;

        Title = assignment is null ? "Kaart" : $"Kaart · {assignment.Code}";

        var segments = await _store.ListAsync<Segment>(_operationId);
        var mySegment = assignment is null ? null : segments.FirstOrDefault(s => s.Id == assignment.SegmentId);

        _segmentLayer.Features = segments.Where(s => s.Boundary.Count >= 3)
            .Select(s => SegmentFeature(s, highlighted: s.Id == mySegment?.Id || mySegment is null))
            .ToList();
        _segmentLayer.DataHasChanged();

        var clues = await _store.ListAsync<Clue>(_operationId);
        _clueLayer.Features = clues.Select(ClueFeature).ToList();
        _clueLayer.DataHasChanged();

        // Te controleren punten (kleurtreffers): alleen die nog open staan of door ons zijn gedaan.
        var checkPoints = (await _store.ListAsync<CheckPoint>(_operationId))
            .Where(c => c.Status != CheckPointStatus.Dismissed).ToList();
        _checkPointLayer.Features = checkPoints.Select(CheckPointFeature).ToList();
        _checkPointLayer.DataHasChanged();

        await RefreshTracksAsync();
        await RefreshMeAsync(requestFix: true);

        // Inzoomen op de eigen sector, anders op het hele gebied.
        var focus = mySegment is not null ? mySegment.Boundary : segments.SelectMany(s => s.Boundary);
        var focusBounds = GeoBounds.Around(focus);
        _areaBounds = GeoBounds.Around(segments.SelectMany(s => s.Boundary))?.Expand(500);

        if (_focusCheckPointId is { } fid && checkPoints.FirstOrDefault(c => c.Id == fid) is { } focusCp)
        {
            Title = $"Kaart · {focusCp.Code}";
            _homeBox = ToMercatorBox(GeoBounds.Around([focusCp.Position])!.Value.Expand(150));
            ZoomToArea();
        }
        else if (focusBounds is { } fb)
        {
            _homeBox = ToMercatorBox(fb.Expand(80));
            ZoomToArea();
        }
    }

    private async Task RefreshTracksAsync()
    {
        var tracks = (await _store.ListAsync<Track>(_operationId))
            .Where(t => t.MemberId == _session.MemberId && (_assignmentId is null || t.AssignmentId == _assignmentId))
            .ToList();

        // De lopende track staat misschien nog niet (bijgewerkt) in de opslag.
        if (_recorder.Stats.TrackId is { } activeId && tracks.All(t => t.Id != activeId))
            tracks.Add(new Track { Id = activeId });

        var features = new List<IFeature>();
        foreach (var track in tracks)
        {
            var pts = await _points.GetAsync(track.Id);
            if (pts.Count < 2) continue;
            var line = new NtsLineString(pts.Select(p => ToMercator(p.Latitude, p.Longitude)).ToArray());
            var f = new GeometryFeature(line);
            f.Styles.Add(new VectorStyle { Line = new MPen(Blue, 4) });
            features.Add(f);
        }
        _trackLayer.Features = features;
        _trackLayer.DataHasChanged();
    }

    private async Task RefreshMeAsync(bool requestFix)
    {
        if (_recorder.LastSample is { } s && DateTimeOffset.UtcNow - s.Timestamp < TimeSpan.FromMinutes(2))
        {
            _me = s.ToPosition();
        }
        else if (requestFix)
        {
            try
            {
                var loc = await Geolocation.Default.GetLastKnownLocationAsync()
                          ?? await Geolocation.Default.GetLocationAsync(
                              new GeolocationRequest(GeolocationAccuracy.Medium, TimeSpan.FromSeconds(10)));
                if (loc is not null) _me = new GeoPosition(loc.Latitude, loc.Longitude, null, loc.Accuracy);
            }
            catch (Exception) { /* geen locatie: kaart werkt verder gewoon */ }
        }

        if (_me is not { } me) return;
        var (x, y) = SphericalMercator.FromLonLat(me.Longitude, me.Latitude);
        var f = new PointFeature(x, y);
        f.Styles.Add(new SymbolStyle
        {
            SymbolScale = 0.7,
            Fill = new MBrush(Blue),
            Outline = new MPen(White, 3),
        });
        _meLayer.Features = [f];
        _meLayer.DataHasChanged();
    }

    private void OnStatsChanged(object? sender, TrackStats stats) =>
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_refreshingTrack) return;
            _refreshingTrack = true;
            try
            {
                await RefreshTracksAsync();
                await RefreshMeAsync(requestFix: false);
            }
            finally
            {
                _refreshingTrack = false;
            }
        });

    // ---------- Features ----------

    private static IFeature SegmentFeature(Segment s, bool highlighted)
    {
        var ring = s.Boundary.Append(s.Boundary[0]).Select(p => ToMercator(p.Latitude, p.Longitude)).ToArray();
        var f = new GeometryFeature(new NtsPolygon(new NtsLinearRing(ring)));
        var colour = highlighted ? Orange : Grey;
        f.Styles.Add(new VectorStyle
        {
            Fill = new MBrush(new MColor(colour.R, colour.G, colour.B, highlighted ? 50 : 25)),
            Outline = new MPen(colour, highlighted ? 4 : 2),
        });
        f.Styles.Add(new LabelStyle
        {
            Text = s.Code,
            ForeColor = White,
            BackColor = new MBrush(highlighted ? Orange : Grey),
        });
        return f;
    }

    private static IFeature ClueFeature(Clue c)
    {
        var (x, y) = SphericalMercator.FromLonLat(c.Position.Longitude, c.Position.Latitude);
        var f = new PointFeature(x, y);
        f.Styles.Add(new SymbolStyle { SymbolScale = 0.55, Fill = new MBrush(Red), Outline = new MPen(White, 2) });
        f.Styles.Add(new LabelStyle
        {
            Text = c.Code,
            ForeColor = White,
            BackColor = new MBrush(Dark),
            Offset = new MOffset(0, -22),
        });
        return f;
    }

    private static IFeature CheckPointFeature(CheckPoint c)
    {
        var (x, y) = SphericalMercator.FromLonLat(c.Position.Longitude, c.Position.Latitude);
        var f = new PointFeature(x, y);
        bool done = CheckPointTasks.IsDone(c);
        var fill = c.MatchedColourHex is { Length: 7 } hex && !done ? FromHex(hex) : Grey;
        f.Styles.Add(new SymbolStyle
        {
            SymbolType = Mapsui.Styles.SymbolType.Rectangle,
            SymbolScale = 0.6,
            Fill = new MBrush(fill),
            Outline = new MPen(done ? White : Dark, 3),
        });
        f.Styles.Add(new LabelStyle
        {
            Text = done ? $"{c.Code} ✓" : c.Code,
            ForeColor = White,
            BackColor = new MBrush(done ? Grey : new MColor(245, 124, 0)),
            Offset = new MOffset(0, -22),
        });
        return f;
    }

    private static MColor FromHex(string hex) =>
        new(Convert.ToInt32(hex[1..3], 16), Convert.ToInt32(hex[3..5], 16), Convert.ToInt32(hex[5..7], 16));

    private static NtsCoordinate ToMercator(double lat, double lon)
    {
        var (x, y) = SphericalMercator.FromLonLat(lon, lat);
        return new NtsCoordinate(x, y);
    }

    private static MRect ToMercatorBox(GeoBounds b)
    {
        var (minX, minY) = SphericalMercator.FromLonLat(b.MinLongitude, b.MinLatitude);
        var (maxX, maxY) = SphericalMercator.FromLonLat(b.MaxLongitude, b.MaxLatitude);
        return new MRect(minX, minY, maxX, maxY);
    }

    // ---------- Knoppen ----------

    private void CenterOnMe()
    {
        if (_me is not { } me)
        {
            ShowStatus("Nog geen positie bekend.");
            return;
        }
        var (x, y) = SphericalMercator.FromLonLat(me.Longitude, me.Latitude);
        _map.Navigator.CenterOnAndZoomTo(new MPoint(x, y), 1.2); // ≈ zoom 17
    }

    /// <summary>
    /// Zoom naar de sector. Heeft de kaart nog geen afmeting (net geopend), dan gebeurt het
    /// zodra de kaart op het scherm staat.
    /// </summary>
    private async void ToggleDroneZones()
    {
        if (_airspacesShown)
        {
            _airspacesShown = false;
            _airspaceLayer.Enabled = false;
            _airspaceLayer.DataHasChanged();
            _shownZones = null;
            _crosshair.IsVisible = _zoneInfoButton.IsVisible = false;
            ShowStatus("Luchtruim uit.");
            return;
        }

        // Voorkeur: de officiële dronezones (IenW). Anders het luchtruim van openAIP.
        var zones = await _geozones.GetAsync();
        if (zones is { Zones.Count: > 0 })
        {
            _airspaceLayer.Features = zones.Zones.SelectMany(GeoZoneFeatures).ToList();
            _airspaceLayer.Enabled = true;
            _airspaceLayer.DataHasChanged();
            _airspacesShown = true;
            _shownZones = zones;
            _crosshair.IsVisible = _zoneInfoButton.IsVisible = true;
            ShowStatus($"Officiële dronezones aan ({zones.Zones.Count}, geldig vanaf {zones.ValidFrom:dd-MM-yyyy}). " +
                       "Rood = verboden, oranje = toestemming, blauw = vliegveld, paars = gevoelig, geel = beperkt. Check ook GoDrone.");
            return;
        }

        var set = await _airspaces.GetAsync();
        if (set is null || set.Items.Count == 0)
        {
            ShowStatus(_session.IsJoined
                ? "Dronezones niet beschikbaar (geen verbinding, of nog geen zoneringsbestand op de server)."
                : "Dronezones zijn alleen beschikbaar als je bent aangemeld bij een server.");
            return;
        }

        _airspaceLayer.Features = set.Items.SelectMany(AirspaceFeatures).ToList();
        _airspaceLayer.Enabled = true;
        _airspaceLayer.DataHasChanged();
        _airspacesShown = true;
        ShowStatus($"Luchtruim (openAIP) aan: {set.Items.Count} zones. Niet de officiële dronezones. Check altijd GoDrone vóór de vlucht.");
    }

    /// <summary>Welke officiële dronezones gelden onder het kruisje (midden van de kaart)?</summary>
    private async Task ShowZonesAtCrosshairAsync()
    {
        if (_shownZones is null) return;
        var viewport = _map.Navigator.Viewport;
        var (lon, lat) = SphericalMercator.ToLonLat(viewport.CenterX, viewport.CenterY);
        var point = new GeoPosition(lat, lon);
        var zones = ZoneQuery.At(_shownZones, point);

        string where = _me is { } me ? $" ({CheckPointTasks.DistanceText(me, point)} van jou)" : "";
        await DisplayAlertAsync(
            zones.Count == 0 ? "Geen dronezone" : zones.Count == 1 ? zones[0].Name : $"{zones.Count} dronezones",
            $"{lat:0.00000}, {lon:0.00000}{where}\n\n{ZoneQuery.DescribeAll(zones)}\n\nBron: {_shownZones.Provider}, geldig vanaf {_shownZones.ValidFrom:dd-MM-yyyy}. Controleer vóór de vlucht ook GoDrone.",
            "OK");
    }

    private static IEnumerable<IFeature> GeoZoneFeatures(GeoZone z)
    {
        var colour = z.Kind switch
        {
            "prohibited" => new MColor(213, 0, 0),
            "authorization" => new MColor(255, 109, 0),
            "airtraffic" => new MColor(41, 98, 255),
            "limited" => new MColor(255, 171, 0),
            _ => new MColor(170, 0, 255),
        };
        bool important = z.Kind is "prohibited" or "authorization";
        foreach (var ring in z.Polygons.Where(r => r.Count >= 3))
        {
            var coords = ring.Append(ring[0]).Select(p => ToMercator(p.Latitude, p.Longitude)).ToArray();
            var f = new GeometryFeature(new NtsPolygon(new NtsLinearRing(coords)));
            f.Styles.Add(new VectorStyle
            {
                Fill = new MBrush(new MColor(colour.R, colour.G, colour.B, important ? 60 : 30)),
                Outline = new MPen(colour, important ? 2 : 1),
            });
            // Alleen bij verboden/toestemming een naam: anders wordt de kaart onleesbaar (honderden kleine zones).
            if (important)
                f.Styles.Add(new LabelStyle
                {
                    Text = z.Name,
                    ForeColor = White,
                    BackColor = new MBrush(new MColor(colour.R, colour.G, colour.B, 200)),
                });
            yield return f;
        }
    }

    private static IEnumerable<IFeature> AirspaceFeatures(Airspace a)
    {
        var colour = a.Kind switch
        {
            "prohibited" => new MColor(213, 0, 0),
            "restricted" => new MColor(255, 109, 0),
            "danger" => new MColor(255, 214, 0),
            "ctr" => new MColor(41, 98, 255),
            "atz" => new MColor(170, 0, 255),
            _ => new MColor(96, 125, 139),
        };
        foreach (var ring in a.Polygons.Where(r => r.Count >= 3))
        {
            var coords = ring.Append(ring[0]).Select(p => ToMercator(p.Latitude, p.Longitude)).ToArray();
            var f = new GeometryFeature(new NtsPolygon(new NtsLinearRing(coords)));
            f.Styles.Add(new VectorStyle
            {
                Fill = new MBrush(new MColor(colour.R, colour.G, colour.B, 30)),
                Outline = new MPen(colour, 2),
            });
            f.Styles.Add(new LabelStyle
            {
                Text = $"{a.Name} ({a.Lower})",
                ForeColor = White,
                BackColor = new MBrush(new MColor(colour.R, colour.G, colour.B, 200)),
            });
            yield return f;
        }
    }

    private void ZoomToArea()
    {
        if (_homeBox is not { } box) return;

        if (_mapControl.Width > 0 && _mapControl.Height > 0)
        {
            _map.Navigator.ZoomToBox(box, MBoxFit.Fit);
            return;
        }
        if (_zoomPending) return;
        _zoomPending = true;
        _mapControl.SizeChanged += OnFirstSize;
    }

    private void OnFirstSize(object? sender, EventArgs e)
    {
        if (_mapControl.Width <= 0 || _mapControl.Height <= 0) return;
        _mapControl.SizeChanged -= OnFirstSize;
        _zoomPending = false;
        // Even wachten tot Mapsui de nieuwe afmeting zelf verwerkt heeft.
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(250), ZoomToArea);
    }

    private async Task DownloadAsync()
    {
        if (_downloadCts is not null)
        {
            _downloadCts.Cancel();
            return;
        }
        if (_areaBounds is not { } area)
        {
            ShowStatus("Geen zoekgebied bekend.");
            return;
        }

        // Achtergrondkaart en (met server) dronezones samen opslaan.
        var stores = new List<TileStore> { _offline.Brt };
        // Dronezones en luchtruim ook meteen bewaren voor gebruik zonder bereik.
        _ = _geozones.GetAsync(preferFresh: true);
        _ = _airspaces.GetAsync(preferFresh: true);

        int missing = stores.Sum(st => st.CountMissing(area));
        if (missing == 0)
        {
            double mb = stores.Sum(st => st.SizeBytes()) / 1_048_576.0;
            ShowStatus($"Dit gebied staat al offline op de telefoon ({mb:0} MB kaart opgeslagen).");
            return;
        }
        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            ShowStatus("Geen internet. Sla de kaart op vóór je het veld in gaat.");
            return;
        }

        double estimateMb = missing * 0.02;
        string what = "kaarttegels";
        bool ok = await DisplayAlertAsync("Kaart offline opslaan?",
            $"Het zoekgebied plus 500 m rand: {missing} {what}, ongeveer {estimateMb:0} MB. Liefst via wifi.",
            "Opslaan", "Annuleren");
        if (!ok) return;

        _downloadCts = new CancellationTokenSource();
        _downloadButton.Text = "Stoppen";
        try
        {
            int failed = 0;
            foreach (var store in stores)
            {
                var progress = new Progress<(int Done, int Total)>(p =>
                    ShowStatus($"{store.Name} opslaan… {p.Done} / {p.Total}", keep: true));
                failed += await store.DownloadAsync(area, progress, _downloadCts.Token);
            }
            ShowStatus(failed == 0
                ? "Kaart van het zoekgebied staat offline op de telefoon."
                : $"Klaar, maar {failed} tegels mislukt. Tik nogmaals om ze opnieuw te proberen.");
        }
        catch (OperationCanceledException)
        {
            ShowStatus("Opslaan gestopt. Wat al binnen is, blijft bewaard.");
        }
        finally
        {
            _downloadCts.Dispose();
            _downloadCts = null;
            _downloadButton.Text = "Offline";
        }
    }

    private CancellationTokenSource? _statusCts;

    private void ShowStatus(string text, bool keep = false)
    {
        _status.Text = text;
        _statusBorder.IsVisible = true;
        _statusCts?.Cancel();
        if (keep) return;

        var cts = _statusCts = new CancellationTokenSource();
        _ = Task.Delay(TimeSpan.FromSeconds(5), cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) MainThread.BeginInvokeOnMainThread(() => _statusBorder.IsVisible = false);
        }, TaskScheduler.Default);
    }

    private static Button MakeButton(string text, EventHandler onClick)
    {
        var b = new Button
        {
            Text = text,
            FontSize = 15,
            Padding = new Thickness(6, 0),
            BackgroundColor = Color.FromArgb("#1B1F24"),
        };
        b.Clicked += onClick;
        return b;
    }
}
