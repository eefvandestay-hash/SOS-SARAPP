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

public partial class AssignmentsViewModel(
    EntityStore store,
    AppSession session,
    DemoSeeder seeder,
    TrackRecorder recorder,
    LocalDatabase database) : ObservableObject
{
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
            await seeder.EnsureSeededAsync();

            if (session.ActiveOperationId is not { } opId) return;
            var operation = await store.GetAsync<Operation>(opId);
            Title = operation is null ? "Mijn opdrachten" : $"{operation.Code} · {operation.Name}";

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

            int pending = await store.CountPendingAsync();
            // Er is nog geen server gekoppeld: alles blijft veilig op de telefoon tot de sync er is.
            PendingSyncText = pending == 0
                ? "Niets te versturen"
                : $"{pending} wijziging(en) veilig op de telefoon bewaard · versturen volgt zodra de server er is";
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    private async Task ResetDemoAsync()
    {
        bool ok = await Shell.Current.DisplayAlertAsync(
            "Demo opnieuw beginnen?",
            "Alle opdrachten, tracks, waarnemingen en foto's op deze telefoon worden gewist en de oefenactie begint opnieuw.",
            "Wissen", "Annuleren");
        if (!ok) return;

        if (recorder.IsRecording) await recorder.StopAsync();
        await database.ResetAsync();
        try { Directory.Delete(MediaStore.Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        session.ActiveOperationId = null;
        await LoadAsync();
    }

    [RelayCommand]
    private Task OpenMapAsync() => Shell.Current.GoToAsync(nameof(MapPage));

    [RelayCommand]
    private Task OpenAsync(AssignmentItem item) =>
        Shell.Current.GoToAsync($"{nameof(AssignmentDetailPage)}?id={item.Id}");
}
