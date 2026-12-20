using System.Text.Json;

namespace Spoor.Server.Services;

/// <summary>
/// Het adres waarop telefoons de server bereiken (voor de QR-code). Volgorde:
/// 1. SPOOR_PUBLIC_URL (vaste server);
/// 2. het tijdelijke adres van de Cloudflare-tunnel, opgevraagd bij cloudflared (SPOOR_CLOUDFLARED_METRICS);
/// 3. onbekend: het dashboard gebruikt dan het adres waarmee het zelf geopend is.
/// </summary>
public sealed class PublicUrlService(ServerOptions options, IHttpClientFactory httpFactory, ILogger<PublicUrlService> logger)
{
    private string? _cached;
    private DateTimeOffset _cachedAt;

    public async Task<string?> GetAsync()
    {
        if (!string.IsNullOrWhiteSpace(options.PublicUrl)) return options.PublicUrl.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(options.CloudflaredMetrics)) return null;

        if (_cached is not null && DateTimeOffset.UtcNow - _cachedAt < TimeSpan.FromSeconds(30)) return _cached;
        try
        {
            using var http = httpFactory.CreateClient();
            http.Timeout = TimeSpan.FromSeconds(3);
            // cloudflared geeft bij een "quick tunnel" zijn adres op /quicktunnel: {"hostname":"…trycloudflare.com"}
            var json = await http.GetStringAsync(options.CloudflaredMetrics.TrimEnd('/') + "/quicktunnel");
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("hostname", out var h) && h.GetString() is { Length: > 0 } host)
            {
                _cached = host.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? host.TrimEnd('/') : $"https://{host}";
                _cachedAt = DateTimeOffset.UtcNow;
                return _cached;
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Tunneladres niet op te vragen bij cloudflared");
        }
        return null;
    }
}
