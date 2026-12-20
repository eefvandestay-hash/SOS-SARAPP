using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Spoor.App.Data;
using Spoor.App.Services;
using Spoor.Core.Domain;
using Spoor.Core.Geo;

namespace Spoor.App.ViewModels;

/// <summary>Keuzetegel voor het soort waarneming.</summary>
public partial class ClueTypeOption(ClueType type, string icon) : ObservableObject
{
    private static readonly Color Selected = Color.FromArgb("#F57C00");

    public ClueType Type { get; } = type;
    public string Icon { get; } = icon;
    public string Label { get; } = DutchText.Of(type);

    [ObservableProperty]
    private bool isSelected;

    public Color Background => IsSelected ? Selected : Colors.White;
    public Color Foreground => IsSelected ? Colors.White : Color.FromArgb("#1B1F24");

    partial void OnIsSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(Background));
        OnPropertyChanged(nameof(Foreground));
    }
}

/// <summary>Gemaakte foto in het meldscherm.</summary>
public sealed class PhotoItem(StoredMedia media)
{
    public StoredMedia Media { get; } = media;
    public ImageSource Source { get; } = ImageSource.FromFile(media.LocalPath);
}

/// <summary>
/// Waarneming melden. Tijdstip = moment van openen (dan zag de zoeker het), positie = laatste GPS
/// van de lopende track of een nieuwe meting. Werkt volledig offline.
/// </summary>
public partial class ClueReportViewModel(
    EntityStore store,
    ClueService clues,
    MediaStore media,
    TrackRecorder recorder,
    AppSession session,
    CheckPointTasks checkPoints) : ObservableObject, IQueryAttributable
{
    private static readonly TimeSpan FreshFix = TimeSpan.FromSeconds(30);

    private Assignment? _assignment;
    private Guid _operationId;
    private GeoPosition? _position;
    private DateTimeOffset _observedAt = DateTimeOffset.UtcNow;
    private bool _saved;

    public ObservableCollection<ClueTypeOption> TypeOptions { get; } =
    [
        new(ClueType.Person, "🧍"),
        new(ClueType.Clothing, "👕"),
        new(ClueType.Object, "🎒"),
        new(ClueType.Footprint, "👣"),
        new(ClueType.Witness, "🗣️"),
        new(ClueType.Other, "❓"),
    ];

    public ObservableCollection<PhotoItem> Photos { get; } = [];

    [ObservableProperty] private string headerText = "Waarneming";
    [ObservableProperty] private string timeText = "";
    [ObservableProperty] private string description = "";
    [ObservableProperty] private bool leftInPlace = true;
    [ObservableProperty] private bool isPerson;
    [ObservableProperty] private bool hasPhotos;
    [ObservableProperty] private string positionText = "GPS-positie bepalen…";
    [ObservableProperty] private Color positionColour = Colors.Gray;
    [ObservableProperty] private bool isLocating;
    [ObservableProperty] private bool isBusy;

    private CheckPoint? _checkPoint;

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("checkPointId", out var cpRaw) && Guid.TryParse(cpRaw?.ToString(), out var cpId))
            _ = LoadCheckPointAsync(cpId);
        else if (query.TryGetValue("assignmentId", out var raw) && Guid.TryParse(raw?.ToString(), out var id))
            _ = LoadAsync(id);
        else if (session.ActiveOperationId is { } op)
        {
            _operationId = op;
            _ = LocateAsync();
        }
    }

    private async Task LoadAsync(Guid assignmentId)
    {
        _observedAt = DateTimeOffset.UtcNow;
        TimeText = $"Waargenomen om {_observedAt.ToLocalTime():HH:mm}";

        _assignment = await store.GetAsync<Assignment>(assignmentId);
        if (_assignment is not null)
        {
            _operationId = _assignment.OperationId;
            var segment = await store.GetAsync<Segment>(_assignment.SegmentId);
            HeaderText = segment is null ? _assignment.Code : $"{_assignment.Code} · sector {segment.Code}";
        }
        await LocateAsync();
    }

    /// <summary>Waarneming bij een te controleren punt (kleurtreffer): koppelen aan het punt en de lopende opdracht.</summary>
    private async Task LoadCheckPointAsync(Guid checkPointId)
    {
        _observedAt = DateTimeOffset.UtcNow;
        TimeText = $"Waargenomen om {_observedAt.ToLocalTime():HH:mm}";

        _checkPoint = await store.GetAsync<CheckPoint>(checkPointId);
        if (_checkPoint is null) return;
        _operationId = _checkPoint.OperationId;
        HeaderText = $"Controlepunt {_checkPoint.Code}";

        // Lopende opdracht van mijn team (als die er is), zodat de waarneming daar ook bij hoort.
        if (_checkPoint.AssignedTeamId is { } team)
            _assignment = (await store.ListAsync<Assignment>(_operationId))
                .FirstOrDefault(a => a.TeamId == team && a.Status == AssignmentStatus.InProgress);
        await LocateAsync();
    }

    // ---------- Type ----------

    [RelayCommand]
    private void SelectType(ClueTypeOption option)
    {
        foreach (var o in TypeOptions) o.IsSelected = o == option;
        IsPerson = option.Type == ClueType.Person;
    }

    // ---------- Foto's ----------

    [RelayCommand]
    private async Task TakePhotoAsync()
    {
        if (!MediaPicker.Default.IsCaptureSupported)
        {
            await Shell.Current.DisplayAlertAsync("Geen camera", "Dit toestel kan geen foto's maken.", "OK");
            return;
        }
        try
        {
            var photo = await MediaPicker.Default.CapturePhotoAsync();
            if (photo is null) return; // geannuleerd

            await using var stream = await photo.OpenReadAsync();
            var stored = await media.SaveAsync(stream, _operationId);
            Photos.Add(new PhotoItem(stored));
            HasPhotos = true;
        }
        catch (PermissionException)
        {
            await Shell.Current.DisplayAlertAsync("Camera nodig", "Geef SPOOR toegang tot de camera in de instellingen.", "OK");
        }
    }

    [RelayCommand]
    private async Task RemovePhotoAsync(PhotoItem item)
    {
        if (!await Shell.Current.DisplayAlertAsync("Foto verwijderen?", "Deze foto wordt niet bewaard.", "Verwijderen", "Annuleren"))
            return;
        Photos.Remove(item);
        media.Delete(item.Media);
        HasPhotos = Photos.Count > 0;
    }

    // ---------- Positie ----------

    [RelayCommand]
    private async Task LocateAsync()
    {
        if (IsLocating) return;
        try
        {
            IsLocating = true;
            PositionText = "GPS-positie bepalen…";
            PositionColour = Colors.Gray;

            // 1. Lopende track: laatste meting is meestal seconden oud en nauwkeurig.
            if (recorder.LastSample is { } s && DateTimeOffset.UtcNow - s.Timestamp < FreshFix)
            {
                SetPosition(s.ToPosition());
                return;
            }

            // 2. Nieuwe meting (GPS werkt zonder mobiel bereik).
            var location = await Geolocation.Default.GetLocationAsync(
                new GeolocationRequest(GeolocationAccuracy.Best, TimeSpan.FromSeconds(20)));

            // 3. Laatst bekende positie van het toestel als noodoplossing.
            location ??= await Geolocation.Default.GetLastKnownLocationAsync();

            if (location is null)
            {
                _position = null;
                PositionText = "Geen GPS-positie. Ga zo mogelijk onder de bomen vandaan en probeer opnieuw.";
                PositionColour = Color.FromArgb("#C62828");
                return;
            }
            SetPosition(new GeoPosition(location.Latitude, location.Longitude, location.Altitude, location.Accuracy));
        }
        catch (Exception ex) when (ex is PermissionException or FeatureNotEnabledException or FeatureNotSupportedException)
        {
            _position = null;
            PositionText = "Locatie staat uit. Zet locatie aan en probeer opnieuw.";
            PositionColour = Color.FromArgb("#C62828");
        }
        finally
        {
            IsLocating = false;
        }
    }

    private void SetPosition(GeoPosition p)
    {
        _position = p;
        string acc = p.AccuracyMeters is { } a ? $" (±{a:0} m)" : "";
        PositionText = $"{p}{acc}";
        PositionColour = p.AccuracyMeters is null or <= 15 ? Color.FromArgb("#2E7D32") : Color.FromArgb("#F57C00");
    }

    // ---------- Opslaan ----------

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy) return;

        var type = TypeOptions.FirstOrDefault(o => o.IsSelected)?.Type;
        if (type is null)
        {
            await Shell.Current.DisplayAlertAsync("Wat heb je gevonden?", "Kies eerst het soort waarneming.", "OK");
            return;
        }
        if (string.IsNullOrWhiteSpace(Description) && Photos.Count == 0)
        {
            await Shell.Current.DisplayAlertAsync("Omschrijving of foto", "Maak een foto of schrijf kort op wat je ziet.", "OK");
            return;
        }
        if (_position is not { } position)
        {
            await Shell.Current.DisplayAlertAsync("Geen positie", "Zonder GPS-positie kan de waarneming niet worden teruggevonden. Probeer de positie opnieuw te bepalen.", "OK");
            return;
        }

        try
        {
            IsBusy = true;
            var clue = await clues.ReportAsync(_assignment, _operationId, type.Value, Description, position,
                _observedAt, LeftInPlace, Photos.Select(p => p.Media).ToList());
            _saved = true;
            if (_checkPoint is not null)
                await checkPoints.SetStatusAsync(_checkPoint, CheckPointStatus.CheckedClueFound, null, clue.Id);

            if (type == ClueType.Person)
                await Shell.Current.DisplayAlertAsync("Vermiste gevonden?",
                    $"{clue.Code} is opgeslagen. Meld dit NU direct bij de zoekleider via portofoon of telefoon. Wacht niet op synchronisatie.",
                    "Begrepen");

            await Shell.Current.GoToAsync("..");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Bij verlaten zonder opslaan: gemaakte foto's opruimen.</summary>
    public void DiscardIfUnsaved()
    {
        if (_saved) return;
        foreach (var p in Photos) media.Delete(p.Media);
        Photos.Clear();
    }
}
