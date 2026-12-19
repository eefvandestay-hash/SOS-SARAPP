using Spoor.Core.Domain;

namespace Spoor.App.Data;

/// <summary>GPS-punten: alleen toevoegen, sleutel (TrackId, Sequence).</summary>
public sealed class TrackPointStore(LocalDatabase database)
{
    public async Task AppendAsync(TrackPoint p)
    {
        var db = await database.GetAsync();
        // OR IGNORE: hetzelfde punt twee keer opslaan is onschadelijk.
        await db.InsertAsync(new TrackPointRow
        {
            TrackId = p.TrackId,
            Sequence = p.Sequence,
            TimestampTicks = p.Timestamp.UtcTicks,
            Latitude = p.Latitude,
            Longitude = p.Longitude,
            AltitudeMeters = p.AltitudeMeters,
            AccuracyMeters = p.AccuracyMeters,
            SpeedMetersPerSecond = p.SpeedMetersPerSecond,
            BearingDegrees = p.BearingDegrees,
        }, "OR IGNORE");
    }

    public async Task<List<TrackPoint>> GetAsync(Guid trackId, int afterSequence = -1, int max = int.MaxValue)
    {
        var db = await database.GetAsync();
        var rows = await db.Table<TrackPointRow>()
            .Where(r => r.TrackId == trackId && r.Sequence > afterSequence)
            .OrderBy(r => r.Sequence)
            .Take(max)
            .ToListAsync();

        return rows.Select(r => new TrackPoint
        {
            TrackId = r.TrackId,
            Sequence = r.Sequence,
            Timestamp = new DateTimeOffset(r.TimestampTicks, TimeSpan.Zero),
            Latitude = r.Latitude,
            Longitude = r.Longitude,
            AltitudeMeters = r.AltitudeMeters,
            AccuracyMeters = r.AccuracyMeters,
            SpeedMetersPerSecond = r.SpeedMetersPerSecond,
            BearingDegrees = r.BearingDegrees,
        }).ToList();
    }

    public async Task<int> CountAsync(Guid trackId)
    {
        var db = await database.GetAsync();
        return await db.Table<TrackPointRow>().Where(r => r.TrackId == trackId).CountAsync();
    }
}
