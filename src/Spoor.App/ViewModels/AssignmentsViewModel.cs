using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Spoor.App.Data;
using Spoor.App.Services;
using Spoor.App.Views;
using Spoor.Core.Domain;

namespace Spoor.App.ViewModels;

/// <summary>Regel in de lijst "Mijn opdrachten".</summary>
public sealed class AssignmentItem
{
    public Guid Id { get; init; }
    public string Code { get; init; } = "";
    public string SegmentCode { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string StatusText { get; init; } = "";
    public Color StatusColour { get; init; } = Colors.Gray;
    public bool IsRecording { get; init; }
}

public partial class AssignmentsViewModel : ObservableObject
{
    private readonly EntityStore store;
    private readonly AppSession session;
    private readonly DemoSeeder seeder;
    private readonly TrackRecorder recorder;
    private readonly LocalDatabase database;
    private readonly SyncEngine sync;
    private readonly DeepLinkService deepLinks;
    private readonly CheckPointTasks checkPoints;
    private bool _navigatingToJoin;

    public AssignmentsViewModel(EntityStore store, AppSession session, DemoSeeder seeder, TrackRecorder recorder,
        LocalDatabase database, SyncEngine sync, DeepLinkService deepLinks, CheckPointTasks checkPoints)
    {
        this.deepLinks = deepLinks;
        // QR-code gescand terwijl de app al open is: naar het aanmeldscherm (dat vult alles in).
        deepLinks.JoinLinkReceived += async (_, _) =>
        {
            if (Shell.Current?.CurrentPage is not JoinPage) await GoToJoinAsync();
        };
        this.store = store;
        this.session = session;
        this.seeder = seeder;
        this.recorder = recorder;
        this.database = database;
        this.sync = sync;
        this.checkPoints = checkPoints;

        sync.StatusChanged += (_, s) => MainThread.BeginInvokeOnMainThread(() => ShowStatus(s));
        sync.DataPulled += (_, _) => MainThread.BeginInvokeOnMainThread(async () => await ReloadListAsync());
    }

    public ObservableCollection<AssignmentItem> Items { get; } = [];

    [ObservableProperty]
    private string title = "Mijn opdrachten";

    /// <summary>Alleen voor de trek-om-te-verversen-animatie; het laden zelf zet hem uit.</summary>
    [ObservableProperty]
    private bool isRefreshing;

    [ObservableProperty]
    private string pendingSyncText = "";

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            await session.LoadAsync();
            if (deepLinks.HasPending || (!session.IsJoined && !session.DemoMode))
            {
                await GoToJoinAsync();
                return;
            }

            if (session.DemoMode) await seeder.EnsureSeededAsync();
            else
            {
                sync.Start();
                _ = sync.SyncNowAsync();
            }

            await ReloadListAsync();
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private async Task ReloadListAsync()
    {
        {
            if (session.ActiveOperationId is not { } opId) return;
            var operation = await store.GetAsync<Operation>(opId);
            Title = operation is not null ? $"{operation.Code} · {operation.Name}"
                  : !string.IsNullOrEmpty(session.OperationTitle) ? session.OperationTitle : "Mijn opdrachten";

            // Teams waar ik nu in zit
            var myTeams = (await store.ListAsync<TeamMembership>(opId))
                .Where(m => m.MemberId == session.MemberId && m.LeftAt is null)
                .Select(m => m.TeamId)
                .ToHashSet();

            var segments = (await store.ListAsync<Segment>(opId)).ToDictionary(s => s.Id);
            var assignments = (await store.ListAsync<Assignment>(opId))
                .Where(a => myTeams.Contains(a.TeamId) && a.Status != AssignmentStatus.Draft)
                // Lopend bovenaan, dan nieuw, dan afgerond
                .OrderBy(a => a.Status switch
                {
                    AssignmentStatus.InProgress => 0,
                    AssignmentStatus.Issued or AssignmentStatus.Accepted => 1,
                    _ => 2,
                })
                .ThenBy(a => a.Code);

            int openPoints = await checkPoints.OpenCountAsync(opId);
            CheckPointsText = openPoints > 0 ? $"Punten ({openPoints})" : "Punten";

            Items.Clear();
            foreach (var a in assignments)
            {
                segments.TryGetValue(a.SegmentId, out var seg);
                Items.Add(new AssignmentItem
                {
                    Id = a.Id,
                    Code = a.Code,
                    SegmentCode = seg?.Code ?? "?",
                    Subtitle = seg is null
                        ? DutchText.Of(a.Method)
                        : $"Sector {seg.Code} · {DutchText.Of(a.Method)} · {DutchText.Hectares(seg.AreaSquareMeters)}",
                    StatusText = recorder.ActiveAssignmentId == a.Id ? "● Tracking" : DutchText.Of(a.Status),
                    StatusColour = DutchText.ColourOf(a.Status),
                    IsRecording = recorder.ActiveAssignmentId == a.Id,
                });
            }

            if (session.DemoMode)
            {
                int pending = await store.CountPendingAsync();
                PendingSyncText = $"Demo zonder server · {pending} wijziging(en) blijven op deze telefoon";
            }
            else ShowStatus(sync.Status);
        }
    }

    private void ShowStatus(SyncStatus s)
    {
        if (session.DemoMode) return;
        string pending = s.Pending > 0 ? $" · {s.Pending} wachtend" : "";
        string last = s.LastSuccessAt is { } t ? $" {t.ToLocalTime():HH:mm}" : "";
        PendingSyncText = s.State switch
        {
            SyncState.Syncing => "Synchroniseren…",
            SyncState.Idle => $"✓ Gesynchroniseerd{last}{pending}",
            SyncState.Offline => $"Offline: alles blijft bewaard{pending}",
            SyncState.NeedsRejoin => "Opnieuw aanmelden nodig (menu ⋮ → Afmelden)",
            SyncState.Error => $"Sync-fout, wordt opnieuw geprobeerd{pending}",
            _ => "",
        };
    }

    private async Task GoToJoinAsync()
    {
        if (_navigatingToJoin) return;
        _navigatingToJoin = true;
        try
        {
            // Wachten tot Shell klaar is (bij het opstarten van de app).
            await Task.Yield();
            await Shell.Current.GoToAsync(nameof(JoinPage));
        }
        finally
        {
            _navigatingToJoin = false;
        }
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        int pending = await store.CountPendingAsync();
        string warning = pending > 0 && !session.DemoMode
            ? $"Let op: {pending} wijzigingen zijn nog niet verstuurd. Die worden verstuurd als je je opnieuw aanmeldt bij dezelfde actie."
            : "Je kunt je daarna aanmelden bij een andere actie.";
        if (!await Shell.Current.DisplayAlertAsync("Afmelden?", warning, "Afmelden", "Annuleren")) return;

        if (recorder.IsRecording) await recorder.StopAsync();
        sync.Stop();
        await session.SignOutAsync();
        Items.Clear();
        await GoToJoinAsync();
    }

    [RelayCommand]
    private async Task ResetDemoAsync()
    {
        if (!session.DemoMode)
        {
            await Shell.Current.DisplayAlertAsync("Alleen in de demo",
                "Je bent aangemeld bij een echte actie. Gebruik Afmelden om te stoppen.", "OK");
            return;
        }

        bool ok = await Shell.Current.DisplayAlertAsync(
            "Demo opnieuw beginnen?",
            "Alle opdrachten, tracks, waarnemingen en foto's op deze telefoon worden gewist en de oefenactie begint opnieuw.",
            "Wissen", "Annuleren");
        if (!ok) return;

        if (recorder.IsRecording) await recorder.StopAsync();
        await database.ResetAsync();
        try { Directory.Delete(MediaStore.Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        session.ActiveOperationId = null;
        Preferences.Default.Remove("spoor.demo_operation_id");
        await LoadAsync();
    }

    [RelayCommand]
    private Task OpenMapAsync() => Shell.Current.GoToAsync(nameof(MapPage));

    /// <summary>"Punten" of "Punten (3)" als er nog kleurtreffers te controleren zijn.</summary>
    [ObservableProperty]
    private string checkPointsText = "Punten";

    [RelayCommand]
    private Task OpenCheckPointsAsync() => Shell.Current.GoToAsync(nameof(CheckPointsPage));

    [RelayCommand]
    private Task OpenAsync(AssignmentItem item) =>
        Shell.Current.GoToAsync($"{nameof(AssignmentDetailPage)}?id={item.Id}");
}
