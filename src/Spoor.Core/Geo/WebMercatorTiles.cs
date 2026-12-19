namespace Spoor.Core.Geo;

/// <summary>Tegel in het standaard web-mercator-raster (zoals OSM en PDOK EPSG:3857): {z}/{x}/{y}.</summary>
public readonly record struct TileId(int Zoom, int X, int Y);

/// <summary>
/// Rekent tegels uit voor het offline opslaan van een kaartgebied.
/// Platformonafhankelijk zodat het hier getest kan worden.
/// </summary>
public static class WebMercatorTiles
{
    public const double MaxLatitude = 85.05112878;

    public static TileId TileAt(double latitude, double longitude, int zoom)
    {
        double lat = Math.Clamp(latitude, -MaxLatitude, MaxLatitude);
        int n = 1 << zoom;
        int x = (int)Math.Floor((longitude + 180.0) / 360.0 * n);
        double latRad = lat * Math.PI / 180.0;
        int y = (int)Math.Floor((1.0 - Math.Log(Math.Tan(latRad) + 1.0 / Math.Cos(latRad)) / Math.PI) / 2.0 * n);
        return new TileId(zoom, Math.Clamp(x, 0, n - 1), Math.Clamp(y, 0, n - 1));
    }

    /// <summary>Alle tegels die een gebied raken, van <paramref name="minZoom"/> t/m <paramref name="maxZoom"/>.</summary>
    public static IEnumerable<TileId> TilesFor(GeoBounds bounds, int minZoom, int maxZoom)
    {
        for (int z = minZoom; z <= maxZoom; z++)
        {
            var nw = TileAt(bounds.MaxLatitude, bounds.MinLongitude, z);
            var se = TileAt(bounds.MinLatitude, bounds.MaxLongitude, z);
            for (int x = nw.X; x <= se.X; x++)
                for (int y = nw.Y; y <= se.Y; y++)
                    yield return new TileId(z, x, y);
        }
    }

    public static int CountTiles(GeoBounds bounds, int minZoom, int maxZoom)
    {
        int total = 0;
        for (int z = minZoom; z <= maxZoom; z++)
        {
            var nw = TileAt(bounds.MaxLatitude, bounds.MinLongitude, z);
            var se = TileAt(bounds.MinLatitude, bounds.MaxLongitude, z);
            total += (se.X - nw.X + 1) * (se.Y - nw.Y + 1);
        }
        return total;
    }
}

/// <summary>Rechthoek in WGS84.</summary>
public readonly record struct GeoBounds(double MinLatitude, double MinLongitude, double MaxLatitude, double MaxLongitude)
{
    public static GeoBounds? Around(IEnumerable<GeoPosition> points)
    {
        bool any = false;
        double minLat = 90, minLon = 180, maxLat = -90, maxLon = -180;
        foreach (var p in points)
        {
            any = true;
            minLat = Math.Min(minLat, p.Latitude); maxLat = Math.Max(maxLat, p.Latitude);
            minLon = Math.Min(minLon, p.Longitude); maxLon = Math.Max(maxLon, p.Longitude);
        }
        return any ? new GeoBounds(minLat, minLon, maxLat, maxLon) : null;
    }

    /// <summary>Rand eromheen in meters (zoekers lopen vaak net buiten hun sector).</summary>
    public GeoBounds Expand(double meters)
    {
        double dLat = meters / 111_195.0;
        double midLat = (MinLatitude + MaxLatitude) / 2 * Math.PI / 180;
        double dLon = meters / (111_195.0 * Math.Max(0.1, Math.Cos(midLat)));
        return new(MinLatitude - dLat, MinLongitude - dLon, MaxLatitude + dLat, MaxLongitude + dLon);
    }
}
