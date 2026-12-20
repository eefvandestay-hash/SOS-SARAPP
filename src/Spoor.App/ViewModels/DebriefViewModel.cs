using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Spoor.App.Data;
using Spoor.App.Services;
using Spoor.Core.Domain;

namespace Spoor.App.ViewModels;

/// <summary>
/// Debriefing door de teamleider na het afronden: hoeveel is echt doorzocht, wat zat in de weg,
/// wat moet de zoekleider weten. Gaat mee met de sync; de zoekleider verwerkt het in het dashboard.
/// </summary>
public partial class DebriefViewModel(EntityStore store, AppSession session, ClueService clues) : ObservableObject, IQueryAttributable
{
    private Assignment? _assignment;

    [ObservableProperty] private string headerText = "Debriefing";
    [ObservableProperty] private string durationText = "–";
    [ObservableProperty] private string distanceText = "–";
    [ObservableProperty] private string cluesText = "0";
    [ObservableProperty] private double coverage = 80;
    [ObservableProperty] private string coverageText = "80%";
    [ObservableProperty] private string coverageHint = "";
    [ObservableProperty] private string obstacles = "";
    [ObservableProperty] private string notes = "";
    [ObservableProperty] private bool isBusy;

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("assignmentId", out var raw) && Guid.TryParse(raw?.ToString(), out var id))
            _ = LoadAsync(id);
    }

    private async Task LoadAsync(Guid id)
    {
        _assignment = await store.GetAsync<Assignment>(id);
        if (_assignment is null) return;
        var a = _assignment;

        var segment = await store.GetAsync<Segment>(a.SegmentId);
        HeaderText = segment is null ? a.Code : $"{a.Code} · sector {segment.Code}";

        if (a.StartedAt is { } start)
            DurationText = DutchText.Duration((a.CompletedAt ?? DateTimeOffset.UtcNow) - start);

        double meters = (await store.ListAsync<Track>(a.OperationId))
            .Where(t => t.AssignmentId == a.Id && t.MemberId == session.MemberId)
            .Sum(t => t.LengthMeters);
        DistanceText = DutchText.Distance(meters);
        CluesText = (await clues.ForAssignmentAsync(a)).Count.ToString();

        Coverage = a.ReportedCoveragePercent ?? 80;
        Obstacles = a.Obstacles ?? "";
        Notes = a.DebriefNotes ?? "";
    }

    partial void OnCoverageChanged(double value)
    {
        double rounded = Math.Round(value / 5) * 5;
        if (Math.Abs(rounded - value) > 0.01)
        {
            Coverage = rounded; // roept deze methode opnieuw aan met de afgeronde waarde
            return;
        }
        CoverageText = $"{rounded:0}%";
        CoverageHint = rounded switch
        {
            >= 90 => "Vrijwel alles gezien, volgens de opdracht.",
            >= 70 => "Grotendeels doorzocht, enkele stukken niet goed te zien.",
            >= 40 => "Deels doorzocht: delen overgeslagen of slecht zichtbaar.",
            _ => "Weinig doorzocht: sector moet opnieuw.",
        };
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_assignment is null || IsBusy) return;
        try
        {
            IsBusy = true;
            var a = _assignment;
            a.ReportedCoveragePercent = Coverage;
            a.Obstacles = string.IsNullOrWhiteSpace(Obstacles) ? null : Obstacles.Trim();
            a.DebriefNotes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();
            a.Touch(session.MemberId);
            await store.SaveAsync(a);

            await store.SaveAsync(new LogEntry
            {
                OperationId = a.OperationId,
                MemberId = session.MemberId,
                CreatedByMemberId = session.MemberId,
                CreatedOnDeviceId = session.DeviceId,
                Category = LogCategory.Assignment,
                Message = $"{a.Code}: debriefing ingevuld, dekking {Coverage:0}%"
                          + (a.Obstacles is null ? "" : $", obstakels: {a.Obstacles}"),
                RelatedEntityType = nameof(Assignment),
                RelatedEntityId = a.Id,
            });

            await Shell.Current.GoToAsync("..");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task LaterAsync() => Shell.Current.GoToAsync("..");
}
