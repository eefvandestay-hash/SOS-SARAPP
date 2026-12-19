namespace Spoor.Core.Geo;

/// <summary>
/// Lichte geo-berekeningen die zowel offline op het toestel als op de server werken.
/// Nauwkeurig genoeg voor zoeksectoren (tot enkele km²); zware analyses doet PostGIS.
/// </summary>
public static class GeoMath
{
    public const double EarthRadiusMeters = 6_371_008.8;

    /// <summary>Afstand over de aardbol (haversine) in meters.</summary>
    public static double DistanceMeters(GeoPosition a, GeoPosition b)
    {
        double dLat = ToRad(b.Latitude - a.Latitude);
        double dLon = ToRad(b.Longitude - a.Longitude);
        double h = Math.Pow(Math.Sin(dLat / 2), 2)
                 + Math.Cos(ToRad(a.Latitude)) * Math.Cos(ToRad(b.Latitude)) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 2 * EarthRadiusMeters * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>Totale lengte van een track in meters.</summary>
    public static double PathLengthMeters(IReadOnlyList<GeoPosition> path)
    {
        double total = 0;
        for (int i = 1; i < path.Count; i++) total += DistanceMeters(path[i - 1], path[i]);
        return total;
    }

    /// <summary>Oppervlakte van een polygoon in m² (lokale vlakke projectie rond het zwaartepunt).</summary>
    public static double PolygonAreaSquareMeters(IReadOnlyList<GeoPosition> ring)
    {
        if (ring.Count < 3) return 0;
        var (lat0, lon0) = Centroid(ring);
        double cosLat = Math.Cos(ToRad(lat0));

        double sum = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            var p = ring[i];
            var q = ring[(i + 1) % ring.Count];
            double x1 = ToRad(p.Longitude - lon0) * cosLat * EarthRadiusMeters;
            double y1 = ToRad(p.Latitude - lat0) * EarthRadiusMeters;
            double x2 = ToRad(q.Longitude - lon0) * cosLat * EarthRadiusMeters;
            double y2 = ToRad(q.Latitude - lat0) * EarthRadiusMeters;
            sum += x1 * y2 - x2 * y1;
        }
        return Math.Abs(sum) / 2;
    }

    /// <summary>Ligt het punt binnen de polygoon? (ray casting)</summary>
    public static bool Contains(IReadOnlyList<GeoPosition> ring, GeoPosition point)
    {
        bool inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            var a = ring[i];
            var b = ring[j];
            bool crosses = (a.Latitude > point.Latitude) != (b.Latitude > point.Latitude)
                && point.Longitude < (b.Longitude - a.Longitude) * (point.Latitude - a.Latitude)
                                     / (b.Latitude - a.Latitude) + a.Longitude;
            if (crosses) inside = !inside;
        }
        return inside;
    }

    public static (double Latitude, double Longitude) Centroid(IReadOnlyList<GeoPosition> points)
    {
        if (points.Count == 0) return (0, 0);
        return (points.Average(p => p.Latitude), points.Average(p => p.Longitude));
    }

    private static double ToRad(double deg) => deg * Math.PI / 180.0;
}
