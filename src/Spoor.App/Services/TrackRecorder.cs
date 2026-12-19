using Microsoft.Extensions.Logging;
using Spoor.App.Data;
using Spoor.Core.Domain;
using Spoor.Core.Tracking;

namespace Spoor.App.Services;

/// <summary>Momentopname voor het scherm.</summary>
public sealed record TrackStats(
    bool IsRecording,
    Guid? TrackId,
    DateTimeOffset? StartedAt,
    int PointCount,
    double LengthMeters,
    double? LastAccuracyMeters,
    DateTimeOffset? LastFixAt);

/// <summary>
/// Neemt de GPS-track op voor de lopende opdracht: filtert metingen, bewaart punten direct in SQLite
/// en houdt de samenvatting (aantal, lengte) van de <see cref="Track"/> bij.
/// Eén per app (singleton); blijft werken als het scherm wordt gesloten.
/// </summary>
public sealed class TrackRecorder(
    ILocationTracker tracker,
    EntityStore entities,
    TrackPointStore points,
    AppSession session,
    ILogger<TrackRecorder> logger)
{
    private const int SummarySaveEveryPoints = 15;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TrackPointFilter _filter = new();
    private Track? _track;
    private int _nextSequence;
    private int _pointsSinceSummarySave;
    private double? _lastAccuracy;
    private DateTimeOffset? _lastFixAt;
    private LocationSample? _lastSample;

    /// <summary>Na elk geaccepteerd punt en bij start/stop. Kan op elke thread komen.</summary>
    public event EventHandler<TrackStats>? StatsChanged;

    public bool IsRecording => _track is not null;

    /// <summary>Laatste ruwe GPS-meting tijdens opname (voor waarnemingen: geen extra GPS-aanvraag nodig).</summary>
    public LocationSample? LastSample => _lastSample;
    public Guid? ActiveAssignmentId => _track?.AssignmentId;

    public TrackStats Stats => new(
        IsRecording, _track?.Id, _track?.StartedAt, _track?.PointCount ?? 0,
        _track?.LengthMeters ?? 0, _lastAccuracy, _lastFixAt);

    public async Task StartAsync(Assignment assignment, string notificationText)
    {
        await _gate.WaitAsync();
        try
        {
            if (_track is not null) return;

            var now = DateTimeOffset.UtcNow;
            _track = new Track
            {
                OperationId = assignment.OperationId,
                AssignmentId = assignment.Id,
                TeamId = assignment.TeamId,
                MemberId = session.MemberId,
                DeviceId = session.DeviceId,
                Kind = TrackKind.Foot,
                StartedAt = now,
                CreatedAt = now,
                UpdatedAt = now,
                CreatedByMemberId = session.MemberId,
                UpdatedByMemberId = session.MemberId,
                CreatedOnDeviceId = session.DeviceId,
            };
            await entities.SaveAsync(_track);

            _filter.Reset();
            _nextSequence = 0;
            _pointsSinceSummarySave = 0;
            _lastAccuracy = null;
            _lastFixAt = null;
            _lastSample = null;

            tracker.LocationReceived += OnLocation;
            await tracker.StartAsync(notificationText);
            logger.LogInformation("Track {TrackId} gestart voor opdracht {AssignmentId}", _track.Id, assignment.Id);
        }
        finally
        {
            _gate.Release();
        }
        RaiseStats();
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_track is null) return;

            tracker.LocationReceived -= OnLocation;
            await tracker.StopAsync();

            _track.EndedAt = DateTimeOffset.UtcNow;
            _track.Touch(session.MemberId);
            await entities.SaveAsync(_track);
            logger.LogInformation("Track {TrackId} gestopt: {Count} punten, {Length:F0} m",
                _track.Id, _track.PointCount, _track.LengthMeters);
            _track = null;
        }
        finally
        {
            _gate.Release();
        }
        RaiseStats();
    }

    private async void OnLocation(object? sender, LocationSample sample)
    {
        // async void is hier bewust: event-handler. Alle fouten worden gelogd, nooit doorgegooid.
        try
        {
            await _gate.WaitAsync();
            try
            {
                if (_track is null) return;

                _lastFixAt = sample.Timestamp;
                _lastSample = sample;
                _lastAccuracy = sample.AccuracyMeters;

                var decision = _filter.Evaluate(sample, out double distance);
                if (decision != FilterDecision.Accepted)
                {
                    RaiseStats(); // nauwkeurigheid/laatste fix wel tonen
                    return;
                }

                await points.AppendAsync(new TrackPoint
                {
                    TrackId = _track.Id,
                    Sequence = _nextSequence++,
                    Timestamp = sample.Timestamp,
                    Latitude = sample.Latitude,
                    Longitude = sample.Longitude,
                    AltitudeMeters = sample.AltitudeMeters,
                    AccuracyMeters = sample.AccuracyMeters,
                    SpeedMetersPerSecond = sample.SpeedMetersPerSecond,
                    BearingDegrees = sample.BearingDegrees,
                });

                _track.PointCount++;
                _track.LengthMeters += distance;

                if (++_pointsSinceSummarySave >= SummarySaveEveryPoints)
                {
                    _pointsSinceSummarySave = 0;
                    _track.Touch(session.MemberId);
                    await entities.SaveAsync(_track);
                }
            }
            finally
            {
                _gate.Release();
            }
            RaiseStats();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Fout bij verwerken GPS-punt");
        }
    }

    private void RaiseStats() => StatsChanged?.Invoke(this, Stats);
}
