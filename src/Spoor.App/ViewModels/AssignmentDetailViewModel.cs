using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Spoor.App.Data;
using Spoor.App.Services;
using Spoor.App.Views;
using Spoor.Core.Domain;

namespace Spoor.App.ViewModels;

/// <summary>
/// Opdrachtscherm: bekijken, starten (status Bezig + GPS-track) en afronden.
/// Openen markeert een nieuwe opdracht als "Gezien": zo weet de commandopost dat het team hem heeft.
/// </summary>
public partial class AssignmentDetailViewModel : ObservableObject, IQueryAttributable
{
    private readonly EntityStore _store;
    private readonly TrackRecorder _recorder;
    private readonly AppSession _session;
    private readonly ClueService _clues;
    private readonly IDispatcherTimer _timer;

    private Assignment? _assignment;
    private Segment? _segment;

    public AssignmentDetailViewModel(EntityStore store, TrackRecorder recorder, AppSession session, ClueService clues)
    {
        _store = store;
        _recorder = recorder;
        _session = session;
        _clues = clues;

        _timer = Application.Current!.Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => UpdateTrackingDisplay(_recorder.Stats);
    }

    /// <summary>Door de pagina aangeroepen bij verschijnen.</summary>
    public void Activate()
    {
        _recorder.StatsChanged -= OnStatsChanged;
        _recorder.StatsChanged += OnStatsChanged;
        // Terug van debriefing/waarneming: opnieuw inlezen (kan intussen gewijzigd of gesynchroniseerd zijn).
        if (_assignmentId is { } id) _ = ReloadAsync(id);
        else Refresh();
    }

    private async Task ReloadAsync(Guid id)
    {
        _assignment = await _store.GetAsync<Assignment>(id) ?? _assignment;
        Refresh();
        await UpdateCluesAsync();
    }

    /// <summary>Door de pagina aangeroepen bij verdwijnen; tracking zelf loopt gewoon door.</summary>
    public void Deactivate()
    {
        _timer.Stop();
        _recorder.StatsChanged -= OnStatsChanged;
    }

    // ---------- Weergave ----------

    [ObservableProperty] private string code = "";
    [ObservableProperty] private string statusText = "";
    [ObservableProperty] private Color statusColour = Colors.Gray;
    [ObservableProperty] private string segmentText = "";
    [ObservableProperty] private string segmentDetails = "";
    [ObservableProperty] private string methodText = "";
    [ObservableProperty] private string instructions = "";
    [ObservableProperty] private bool hasInstructions;

    [ObservableProperty] private bool canStart;
    [ObservableProperty] private bool canResume;
    [ObservableProperty] private bool canComplete;
    [ObservableProperty] private bool canReopen;
    [ObservableProperty] private bool canDebrief;
    [ObservableProperty] private string debriefButtonText = "Debriefing invullen";
    [ObservableProperty] private string debriefText = "";
    [ObservableProperty] private bool hasDebrief;
    [ObservableProperty] private bool isRecording;
    [ObservableProperty] private bool isBusy;

    [ObservableProperty] private string cluesText = "";
    [ObservableProperty] private bool hasClues;
    [ObservableProperty] private string elapsedText = "00:00";
    [ObservableProperty] private string distanceText = "0 m";
    [ObservableProperty] private string pointsText = "0";
    [ObservableProperty] private string gpsText = "Wachten op GPS…";
    [ObservableProperty] private Color gpsColour = Colors.Gray;

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("id", out var raw) && Guid.TryParse(raw?.ToString(), out var id))
            _ = LoadAsync(id);
    }

    private Guid? _assignmentId;

    private async Task LoadAsync(Guid id)
    {
        _assignmentId = id;
        _assignment = await _store.GetAsync<Assignment>(id);
        if (_assignment is null) return;
        _segment = await _store.GetAsync<Segment>(_assignment.SegmentId);

        if (_assignment.Status == AssignmentStatus.Issued)
            await ChangeStatusAsync(AssignmentStatus.Accepted, "Opdracht gezien op toestel");

        Refresh();
        await UpdateCluesAsync();
    }

    private async Task UpdateCluesAsync()
    {
        if (_assignment is null) return;
        var list = await _clues.ForAssignmentAsync(_assignment);
        HasClues = list.Count > 0;
        CluesText = string.Join("\n", list.Select(c =>
            $"{c.Code} · {c.ObservedAt.ToLocalTime():HH:mm} · {DutchText.Of(c.Type)}" +
            (string.IsNullOrWhiteSpace(c.Description) ? "" : $" – {c.Description}")));
    }

    private void Refresh()
    {
        if (_assignment is null) return;
        var a = _assignment;

        Code = a.Code;
        StatusText = DutchText.Of(a.Status);
        StatusColour = DutchText.ColourOf(a.Status);
        MethodText = $"{DutchText.Of(a.Method)} · onderlinge afstand {a.PlannedSpacingMeters:0} m";
        Instructions = a.Instructions ?? "";
        HasInstructions = !string.IsNullOrWhiteSpace(a.Instructions);

        if (_segment is not null)
        {
            SegmentText = $"Sector {_segment.Code}";
            SegmentDetails = $"{DutchText.Of(_segment.Terrain)} · {DutchText.Hectares(_segment.AreaSquareMeters)} · prioriteit {_segment.Priority}";
        }

        bool recordingThis = _recorder.ActiveAssignmentId == a.Id;
        bool recordingOther = _recorder.IsRecording && !recordingThis;

        IsRecording = recordingThis;
        CanStart = a.Status is AssignmentStatus.Issued or AssignmentStatus.Accepted && !recordingOther;
        CanResume = a.Status == AssignmentStatus.InProgress && !_recorder.IsRecording;
        CanComplete = a.Status == AssignmentStatus.InProgress;
        CanReopen = a.Status == AssignmentStatus.Completed;
        CanDebrief = a.Status == AssignmentStatus.Completed;
        HasDebrief = a.ReportedCoveragePercent is not null || a.DebriefNotes is not null || a.Obstacles is not null;
        DebriefButtonText = HasDebrief ? "Debriefing aanpassen" : "Debriefing invullen";
        DebriefText = string.Join("\n", new[]
        {
            a.ReportedCoveragePercent is { } c ? $"Dekking: {c:0}%" : null,
            a.Obstacles is { } o ? $"Obstakels: {o}" : null,
            a.DebriefNotes is { } n ? $"Bijzonderheden: {n}" : null,
        }.Where(x => x is not null));

        if (recordingThis) _timer.Start(); else _timer.Stop();
        UpdateTrackingDisplay(_recorder.Stats);
    }

    // ---------- Acties ----------

    [RelayCommand]
    private async Task StartAsync()
    {
        if (_assignment is null || IsBusy) return;
        try
        {
            IsBusy = true;
            if (!await EnsurePermissionsAsync()) return;

            if (_assignment.Status != AssignmentStatus.InProgress)
            {
                _assignment.StartedAt ??= DateTimeOffset.UtcNow;
                await ChangeStatusAsync(AssignmentStatus.InProgress, "Opdracht gestart");
            }
            await _recorder.StartAsync(_assignment, NotificationText());
            Refresh();
        }
        catch (Exception ex)
        {
            await Shell.Current.DisplayAlertAsync("Starten mislukt", ex.Message, "OK");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Na een herstart van de app of telefoon: nieuwe track binnen dezelfde opdracht.</summary>
    [RelayCommand]
    private Task ResumeAsync() => StartAsync();

    [RelayCommand]
    private async Task CompleteAsync()
    {
        if (_assignment is null || IsBusy) return;

        bool ok = await Shell.Current.DisplayAlertAsync(
            "Opdracht afronden?",
            $"De GPS-track stopt en {_assignment.Code} wordt gemeld als afgerond. De debriefing vul je hierna in.",
            "Afronden", "Annuleren");
        if (!ok) return;

        try
        {
            IsBusy = true;
            if (_recorder.ActiveAssignmentId == _assignment.Id)
                await _recorder.StopAsync();

            _assignment.CompletedAt = DateTimeOffset.UtcNow;
            await ChangeStatusAsync(AssignmentStatus.Completed, "Opdracht afgerond");
            Refresh();
        }
        finally
        {
            IsBusy = false;
        }
        // Direct door naar de debriefing, nu alles nog vers is.
        await OpenDebriefAsync();
    }

    [RelayCommand]
    private Task OpenDebriefAsync() =>
        _assignment is null
            ? Task.CompletedTask
            : Shell.Current.GoToAsync($"{nameof(DebriefPage)}?assignmentId={_assignment.Id}");

    [RelayCommand]
    private Task OpenMapAsync() =>
        _assignment is null
            ? Task.CompletedTask
            : Shell.Current.GoToAsync($"{nameof(MapPage)}?assignmentId={_assignment.Id}");

    [RelayCommand]
    private async Task ReopenAsync()
    {
        if (_assignment is null || IsBusy) return;

        bool ok = await Shell.Current.DisplayAlertAsync(
            "Opdracht heropenen?",
            $"{_assignment.Code} gaat terug naar Bezig. Start daarna de tracking opnieuw. De eerdere track en waarnemingen blijven bewaard.",
            "Heropenen", "Annuleren");
        if (!ok) return;

        try
        {
            IsBusy = true;
            _assignment.CompletedAt = null;
            await ChangeStatusAsync(AssignmentStatus.InProgress, "Opdracht heropend");
            Refresh();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task ReportClueAsync() =>
        _assignment is null
            ? Task.CompletedTask
            : Shell.Current.GoToAsync($"{nameof(ClueReportPage)}?assignmentId={_assignment.Id}");

    // ---------- Hulpfuncties ----------

    private async Task ChangeStatusAsync(AssignmentStatus to, string logMessage)
    {
        if (_assignment is null) return;
        if (!StatusRules.CanTransition(_assignment.Status, to)) return;

        _assignment.Status = to;
        _assignment.Touch(_session.MemberId);
        await _store.SaveAsync(_assignment);

        await _store.SaveAsync(new LogEntry
        {
            OperationId = _assignment.OperationId,
            MemberId = _session.MemberId,
            CreatedByMemberId = _session.MemberId,
            CreatedOnDeviceId = _session.DeviceId,
            Category = LogCategory.Assignment,
            Message = $"{_assignment.Code}: {logMessage}",
            RelatedEntityType = nameof(Assignment),
            RelatedEntityId = _assignment.Id,
        });
    }

    private static async Task<bool> EnsurePermissionsAsync()
    {
        var status = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
        if (status != PermissionStatus.Granted)
        {
            await Shell.Current.DisplayAlertAsync(
                "Locatie nodig",
                "Zonder locatietoegang kan SPOOR niet vastleggen waar je gezocht hebt. Zet locatie aan voor SPOOR in de instellingen.",
                "OK");
            return false;
        }
#if ANDROID
        // Android 13+: zonder meldingstoestemming is de tracking-melding onzichtbaar (tracking werkt wel).
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            await Permissions.RequestAsync<Permissions.PostNotifications>();
#endif
        return true;
    }

    private string NotificationText() =>
        _segment is null ? $"{_assignment?.Code} · GPS-track actief" : $"{_assignment?.Code} · sector {_segment.Code} · GPS-track actief";

    private void OnStatsChanged(object? sender, TrackStats stats) =>
        MainThread.BeginInvokeOnMainThread(() => UpdateTrackingDisplay(stats));

    private void UpdateTrackingDisplay(TrackStats s)
    {
        if (_assignment is null || _recorder.ActiveAssignmentId != _assignment.Id) return;

        var now = DateTimeOffset.UtcNow;
        ElapsedText = s.StartedAt is { } start ? DutchText.Duration(now - start) : "00:00";
        DistanceText = DutchText.Distance(s.LengthMeters);
        PointsText = s.PointCount.ToString();

        if (s.LastFixAt is not { } fix || now - fix > TimeSpan.FromSeconds(30))
        {
            GpsText = "Geen GPS-signaal";
            GpsColour = Color.FromArgb("#C62828");
        }
        else if (s.LastAccuracyMeters is { } acc)
        {
            GpsText = $"GPS ±{acc:0} m";
            GpsColour = acc <= 10 ? Color.FromArgb("#2E7D32") : acc <= 30 ? Color.FromArgb("#F57C00") : Color.FromArgb("#C62828");
        }
        else
        {
            GpsText = "GPS actief";
            GpsColour = Color.FromArgb("#2E7D32");
        }
    }
}
