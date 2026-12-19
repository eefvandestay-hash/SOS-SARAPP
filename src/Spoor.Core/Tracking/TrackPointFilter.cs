using Spoor.Core.Geo;

namespace Spoor.Core.Tracking;

/// <summary>Ruwe GPS-meting van het platform (Android/iOS), vóór filtering.</summary>
public readonly record struct LocationSample(
    DateTimeOffset Timestamp,
    double Latitude,
    double Longitude,
    double? AltitudeMeters = null,
    double? AccuracyMeters = null,
    double? SpeedMetersPerSecond = null,
    double? BearingDegrees = null)
{
    public GeoPosition ToPosition() => new(Latitude, Longitude, AltitudeMeters, AccuracyMeters);
}

public sealed record TrackFilterOptions
{
    /// <summary>Metingen onnauwkeuriger dan dit worden genegeerd (bijv. net na opstarten, onder dicht bladerdak).</summary>
    public double MaxAccuracyMeters { get; init; } = 30;
    /// <summary>Minimale verplaatsing voordat een nieuw punt wordt opgeslagen.</summary>
    public double MinDistanceMeters { get; init; } = 3;
    /// <summary>Minimale tijd tussen punten.</summary>
    public TimeSpan MinInterval { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>
    /// Ook bij stilstand wordt na deze tijd een punt opgeslagen: zo is aantoonbaar dat de zoeker er was
    /// (en ziet de commandopost dat de telefoon nog leeft).
    /// </summary>
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Sprongen sneller dan dit (m/s) zijn GPS-fouten. 15 m/s ≈ 54 km/u; zet hoger voor voertuigen.</summary>
    public double MaxSpeedMetersPerSecond { get; init; } = 15;

    public static TrackFilterOptions Foot { get; } = new();
    public static TrackFilterOptions Vehicle { get; } = new() { MinDistanceMeters = 15, MaxSpeedMetersPerSecond = 60 };
}

public enum FilterDecision
{
    Accepted,
    RejectedInaccurate,
    RejectedTooSoon,
    RejectedTooClose,
    RejectedJump,
    RejectedOutOfOrder,
    RejectedInvalid,
}

/// <summary>
/// Bepaalt welke GPS-metingen als trackpunt bewaard worden. Platformonafhankelijk zodat
/// het hier getest kan worden; de app voert er elke meting doorheen.
/// </summary>
public sealed class TrackPointFilter(TrackFilterOptions? options = null)
{
    private readonly TrackFilterOptions _o = options ?? TrackFilterOptions.Foot;
    private LocationSample? _last;

    public LocationSample? LastAccepted => _last;

    public void Reset() => _last = null;

    /// <param name="distanceFromLast">Afstand tot het vorige geaccepteerde punt (0 bij het eerste punt).</param>
    public FilterDecision Evaluate(LocationSample s, out double distanceFromLast)
    {
        distanceFromLast = 0;

        if (!s.ToPosition().IsValid || (s.Latitude == 0 && s.Longitude == 0))
            return FilterDecision.RejectedInvalid;
        if (s.AccuracyMeters is { } acc && (acc < 0 || acc > _o.MaxAccuracyMeters))
            return FilterDecision.RejectedInaccurate;

        if (_last is not { } last)
        {
            _last = s;
            return FilterDecision.Accepted;
        }

        var dt = s.Timestamp - last.Timestamp;
        if (dt <= TimeSpan.Zero) return FilterDecision.RejectedOutOfOrder;

        double d = GeoMath.DistanceMeters(last.ToPosition(), s.ToPosition());

        if (d / dt.TotalSeconds > _o.MaxSpeedMetersPerSecond) return FilterDecision.RejectedJump;

        bool heartbeat = dt >= _o.HeartbeatInterval;
        if (!heartbeat)
        {
            if (dt < _o.MinInterval) return FilterDecision.RejectedTooSoon;
            if (d < _o.MinDistanceMeters) return FilterDecision.RejectedTooClose;
        }

        _last = s;
        distanceFromLast = d;
        return FilterDecision.Accepted;
    }
}
