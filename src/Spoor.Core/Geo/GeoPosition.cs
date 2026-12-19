namespace Spoor.Core.Geo;

/// <summary>
/// WGS84-positie (zoals GPS, GPX/KML en CalTopo). Omrekenen naar RD (EPSG:28992)
/// gebeurt alleen voor weergave op PDOK-kaarten.
/// </summary>
public readonly record struct GeoPosition(
    double Latitude,
    double Longitude,
    double? AltitudeMeters = null,
    double? AccuracyMeters = null)
{
    public bool IsValid =>
        Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180
        && !double.IsNaN(Latitude) && !double.IsNaN(Longitude);

    public override string ToString() =>
        FormattableString.Invariant($"{Latitude:F6}, {Longitude:F6}");
}
