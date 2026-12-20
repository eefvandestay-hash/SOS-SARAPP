// ---------------------------------------------------------------------------
// SPOOR-koppeling voor Kleurscan (één bestand, geen NuGet-pakketten nodig; .NET 6 of nieuwer).
//
// Kopieer dit bestand in het Kleurscan-project. Gebruik:
//
//   var spoor = new SpoorClient("https://xxxx.trycloudflare.com");     // of het vaste serveradres
//   await spoor.LoginAsync(wachtwoordCommandopost);
//   var acties = await spoor.GetOperationsAsync();                     // lijst voor een keuzelijst
//   var resultaat = await spoor.SendHitsAsync(actie.Id, new[]
//   {
//       new SpoorHit(52.2241, 5.8512, "Treffer rood", "DJI_0042.JPG", "#C62828", 0.87, "DJI_0042.JPG"),
//   });
//   // resultaat.Created, resultaat.AssignedToTeam, resultaat.Codes (K-001 …)
//
//   var status = await spoor.GetCheckPointsAsync(actie.Id);           // wat hebben de teams gemeld?
//   foreach (var p in status) Console.WriteLine($"{p.Code}: {SpoorClient.StatusText(p.Status)} {p.ResultNotes}");
//
// Dubbele treffers (zelfde kleur binnen 10 m van een bestaand punt) slaat de server zelf over,
// dus opnieuw versturen na een nieuwe scan van hetzelfde gebied is veilig.
// ---------------------------------------------------------------------------

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Spoor.Integration;

/// <summary>Eén kleurtreffer. Score 0..1 (of leeg). ColourHex als "#RRGGBB".</summary>
public sealed record SpoorHit(
    double Latitude,
    double Longitude,
    string? Name = null,
    string? Description = null,
    string? ColourHex = null,
    double? Score = null,
    string? ImageReference = null);

public sealed record SpoorSendResult(int Created, int Skipped, int AssignedToTeam, IReadOnlyList<string> Codes);

public sealed record SpoorOperation(Guid Id, string Code, string Name, string Status, int Members, int Clues);

public sealed record SpoorPosition(double Latitude, double Longitude);

/// <summary>Status van een te controleren punt zoals het team het meldt.</summary>
public sealed record SpoorCheckPoint(
    Guid Id,
    string Code,
    SpoorPosition Position,
    string? MatchedColourHex,
    double? MatchScore,
    string? SourceImageReference,
    Guid? AssignedTeamId,
    string Status,              // Open, Assigned, EnRoute, CheckedNothing, CheckedClueFound, Dismissed
    DateTimeOffset? CheckedAt,
    string? ResultNotes,
    Guid? ResultClueId);

public sealed class SpoorClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;

    public SpoorClient(string serverUrl, HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri(serverUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromSeconds(30);
    }

    public bool IsLoggedIn => _http.DefaultRequestHeaders.Authorization is not null;

    /// <summary>Inloggen met het wachtwoord van de commandopost (hetzelfde als voor het dashboard).</summary>
    public async Task LoginAsync(string adminPassword, CancellationToken ct = default)
    {
        using var res = await _http.PostAsJsonAsync("api/admin/login", new { password = adminPassword }, Json, ct);
        if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized) throw new SpoorException("Onjuist wachtwoord voor SPOOR.");
        if ((int)res.StatusCode == 429) throw new SpoorException("Te veel inlogpogingen; wacht een paar minuten.");
        await EnsureOk(res);
        var body = await res.Content.ReadFromJsonAsync<LoginResponse>(Json, ct)
                   ?? throw new SpoorException("Leeg antwoord van de server.");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.Token);
    }

    public async Task<IReadOnlyList<SpoorOperation>> GetOperationsAsync(CancellationToken ct = default) =>
        await GetAsync<List<SpoorOperation>>("api/operations", ct);

    /// <summary>Treffers naar SPOOR: de server maakt er te controleren punten van en geeft ze aan het juiste team.</summary>
    public async Task<SpoorSendResult> SendHitsAsync(Guid operationId, IEnumerable<SpoorHit> hits, CancellationToken ct = default)
    {
        RequireLogin();
        using var res = await _http.PostAsJsonAsync($"api/operations/{operationId}/checkpoints", hits.ToList(), Json, ct);
        await EnsureOk(res);
        return await res.Content.ReadFromJsonAsync<SpoorSendResult>(Json, ct) ?? new SpoorSendResult(0, 0, 0, []);
    }

    /// <summary>Alle punten met hun status: zo ziet Kleurscan welke treffers al gecontroleerd zijn.</summary>
    public async Task<IReadOnlyList<SpoorCheckPoint>> GetCheckPointsAsync(Guid operationId, CancellationToken ct = default) =>
        await GetAsync<List<SpoorCheckPoint>>($"api/operations/{operationId}/checkpoints", ct);

    public static string StatusText(string status) => status switch
    {
        "Open" => "Open (nog geen team)",
        "Assigned" => "Bij team, nog te controleren",
        "EnRoute" => "Team onderweg",
        "CheckedNothing" => "Gecontroleerd: niets gevonden",
        "CheckedClueFound" => "Gecontroleerd: waarneming gedaan",
        "Dismissed" => "Vervallen",
        _ => status,
    };

    private async Task<T> GetAsync<T>(string path, CancellationToken ct)
    {
        RequireLogin();
        using var res = await _http.GetAsync(path, ct);
        await EnsureOk(res);
        return await res.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new SpoorException("Leeg antwoord van de server.");
    }

    private void RequireLogin()
    {
        if (!IsLoggedIn) throw new SpoorException("Eerst inloggen bij SPOOR (LoginAsync).");
    }

    private static async Task EnsureOk(HttpResponseMessage res)
    {
        if (res.IsSuccessStatusCode) return;
        string detail = "";
        try { detail = await res.Content.ReadAsStringAsync(); } catch { /* geen inhoud */ }
        throw res.StatusCode switch
        {
            System.Net.HttpStatusCode.Unauthorized => new SpoorException("Niet (meer) ingelogd bij SPOOR. Log opnieuw in."),
            System.Net.HttpStatusCode.NotFound => new SpoorException("Zoekactie niet gevonden op de server."),
            _ => new SpoorException($"SPOOR-server gaf {(int)res.StatusCode} {res.ReasonPhrase}. {detail}".Trim()),
        };
    }

    public void Dispose() => _http.Dispose();

    private sealed record LoginResponse(string Token);
}

public sealed class SpoorException(string message) : Exception(message);
