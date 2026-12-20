using System.Security.Cryptography;
using System.Text;
using Spoor.Core.Domain;
using Spoor.Server.Storage;

namespace Spoor.Server.Auth;

/// <summary>Wie doet het verzoek: een zoeker (één actie) of de zoekleider via het dashboard (alle acties).</summary>
public sealed record Caller(Guid? MemberId, Guid? DeviceId, Guid? OperationId, MemberRole Roles)
{
    /// <summary>Dashboard-beheerder: geen actie-beperking.</summary>
    public bool IsAdmin => OperationId is null && Roles.HasFlag(MemberRole.SearchManager);

    public bool IsSearchManager => Roles.HasFlag(MemberRole.SearchManager);

    /// <summary>Mag persoonsgegevens van de vermiste zien.</summary>
    public bool SeesSensitive => (Roles & (MemberRole.TeamLeader | MemberRole.SearchManager)) != 0;

    public bool CanAccess(Guid? operationId) => IsAdmin || (operationId is { } op && op == OperationId);
}

/// <summary>
/// Ondoorzichtige tokens (willekeurig, alleen de hash wordt bewaard). Geen extra pakketten nodig
/// en direct in te trekken door de rij te verwijderen.
/// </summary>
public sealed class TokenService(ISyncStore store, TimeProvider time)
{
    public static readonly TimeSpan FieldTokenLifetime = TimeSpan.FromDays(14);
    public static readonly TimeSpan AdminTokenLifetime = TimeSpan.FromHours(12);

    public async Task<string> IssueAsync(Caller caller, TimeSpan lifetime)
    {
        string token = Base64Url(RandomNumberGenerator.GetBytes(32));
        await store.SaveTokenAsync(new TokenRecord(Hash(token), caller.MemberId, caller.DeviceId, caller.OperationId,
            caller.Roles, time.GetUtcNow() + lifetime));
        return token;
    }

    public async Task<Caller?> ValidateAsync(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var record = await store.FindTokenAsync(Hash(token));
        if (record is null || record.ExpiresAt < time.GetUtcNow()) return null;
        return new Caller(record.MemberId, record.DeviceId, record.OperationId, record.Roles);
    }

    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    /// <summary>Wachtwoorden vergelijken in constante tijd.</summary>
    public static bool SecretEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public static class CallerHttpExtensions
{
    private const string Key = "spoor.caller";

    public static Caller? GetCaller(this HttpContext ctx) => ctx.Items.TryGetValue(Key, out var c) ? c as Caller : null;

    public static void SetCaller(this HttpContext ctx, Caller caller) => ctx.Items[Key] = caller;

    /// <summary>Leest "Authorization: Bearer …" of (voor afbeeldingen in het dashboard) ?access_token=….</summary>
    public static string? ReadToken(this HttpRequest request)
    {
        string? header = request.Headers.Authorization;
        if (header is not null && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return header["Bearer ".Length..].Trim();
        return request.Query["access_token"].FirstOrDefault();
    }
}

/// <summary>Endpoint-filter: vereist een geldig token (en optioneel beheerdersrechten).</summary>
public sealed class RequireCallerFilter(bool adminOnly) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var tokens = http.RequestServices.GetRequiredService<TokenService>();
        var caller = await tokens.ValidateAsync(http.Request.ReadToken());
        if (caller is null) return Results.Unauthorized();
        if (adminOnly && !caller.IsAdmin) return Results.Forbid();
        http.SetCaller(caller);
        return await next(context);
    }
}
