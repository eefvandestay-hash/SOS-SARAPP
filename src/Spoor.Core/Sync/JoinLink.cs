namespace Spoor.Core.Sync;

/// <summary>
/// Aanmeldlink uit de QR-code. Twee vormen:
/// <list type="bullet">
/// <item><c>https://server/j/123456</c> (staat in de QR; elke camera opent dit)</item>
/// <item><c>spoor://join?server=https%3A%2F%2Fserver&amp;code=123456</c> (opent de app)</item>
/// </list>
/// </summary>
public sealed record JoinLink(string ServerUrl, string Code)
{
    public const string Scheme = "spoor";

    public string ToAppUri() =>
        $"{Scheme}://join?server={Uri.EscapeDataString(ServerUrl)}&code={Code}";

    public string ToWebUri() => $"{ServerUrl.TrimEnd('/')}/j/{Code}";

    public static bool TryParse(string? text, out JoinLink? link)
    {
        link = null;
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)) return false;

        if (uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            var query = ParseQuery(uri.Query);
            if (!query.TryGetValue("server", out var server) || !query.TryGetValue("code", out var code)) return false;
            return Build(server, code, out link);
        }

        if (uri.Scheme is "https" or "http")
        {
            var segments = uri.AbsolutePath.Trim('/').Split('/');
            if (segments.Length < 2 || !segments[^2].Equals("j", StringComparison.OrdinalIgnoreCase)) return false;
            string basePath = string.Join('/', segments[..^2]);
            string server = $"{uri.Scheme}://{uri.Authority}" + (basePath.Length > 0 ? "/" + basePath : "");
            return Build(server, segments[^1], out link);
        }
        return false;
    }

    private static bool Build(string server, string code, out JoinLink? link)
    {
        link = null;
        string digits = new(code.Where(char.IsDigit).ToArray());
        if (digits.Length != 6) return false;
        if (!Uri.TryCreate(server, UriKind.Absolute, out var s) || s.Scheme is not ("https" or "http")) return false;
        link = new JoinLink(server.TrimEnd('/'), digits);
        return true;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            result[Uri.UnescapeDataString(part[..eq])] = Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
        }
        return result;
    }
}
