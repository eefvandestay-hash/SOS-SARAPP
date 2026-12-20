using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Spoor.Core.Domain;
using Spoor.Core.Sync;
using Spoor.Server;
using Spoor.Server.Auth;
using Spoor.Server.Services;
using Spoor.Server.Storage;

var builder = WebApplication.CreateBuilder(args);

// ---------- Instellingen (omgevingsvariabelen) ----------
var options = ServerOptions.FromEnvironment(builder.Configuration);
Directory.CreateDirectory(options.DataDirectory);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddSingleton<ISyncStore>(_ =>
{
#if SPOOR_OFFLINE
    return new InMemorySyncStore();
#else
    return options.UseMemoryStore
        ? new InMemorySyncStore()
        : new SqliteSyncStore(Path.Combine(options.DataDirectory, "spoor.db"));
#endif
});
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<SyncService>();
builder.Services.AddSingleton<OperationService>();
builder.Services.AddSingleton<AttachmentService>();
builder.Services.AddSingleton<PublicUrlService>();
builder.Services.AddSingleton<DroneZoneService>();
builder.Services.AddSingleton<OpenAipService>();
builder.Services.AddSingleton<GeoZoneService>();
builder.Services.AddSingleton<CheckPointService>();

// Zones en overzichten zijn grote JSON-antwoorden: comprimeren scheelt veel op mobiele data.
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.MimeTypes = ["application/json", "text/html", "text/css", "application/javascript", "image/svg+xml"];
});
builder.Services.AddHttpClient();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = AttachmentService.MaxBytes + 1024 * 1024);

// Aanmeldcodes zijn 6 cijfers: raden afremmen.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("join", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "onbekend",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(5) }));
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "onbekend",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(5) }));
});

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseResponseCompression();
app.UseRateLimiter();
app.UseDefaultFiles();
app.UseStaticFiles();

if (options.GeneratedAdminPassword)
    app.Logger.LogWarning("Geen SPOOR_ADMIN_PASSWORD ingesteld. Tijdelijk beheerderswachtwoord: {Password}", options.AdminPassword);

var field = new RequireCallerFilter(adminOnly: false);
var admin = new RequireCallerFilter(adminOnly: true);

// ---------- Algemeen ----------

app.MapGet("/api/health", (TimeProvider t) => Results.Ok(new { status = "ok", time = t.GetUtcNow(), version = ServerOptions.Version }));

// ---------- Aanmelden ----------

app.MapPost("/api/admin/login", async (AdminLoginRequest req, TokenService tokens) =>
{
    if (string.IsNullOrEmpty(req.Password) || !TokenService.SecretEquals(req.Password, options.AdminPassword))
        return Results.Unauthorized();
    var token = await tokens.IssueAsync(new Caller(null, null, null, MemberRole.SearchManager | MemberRole.Administrator),
        TokenService.AdminTokenLifetime);
    return Results.Ok(new AdminLoginResponse(token));
}).RequireRateLimiting("login");

app.MapPost("/api/join", async (JoinRequest req, OperationService ops) =>
{
    var result = await ops.JoinAsync(req);
    return result is null ? Results.NotFound(new { error = "Onbekende of verlopen aanmeldcode." }) : Results.Ok(result);
}).RequireRateLimiting("join");

// ---------- Sync (app en dashboard) ----------

app.MapPost("/api/sync/push", async (PushRequest req, HttpContext ctx, SyncService sync) =>
    Results.Ok(await sync.PushAsync(req, ctx.GetCaller()!))).AddEndpointFilter(field);

app.MapPost("/api/sync/pull", async (PullRequest req, HttpContext ctx, SyncService sync) =>
    Results.Ok(await sync.PullAsync(req, ctx.GetCaller()!))).AddEndpointFilter(field);

// ---------- Bijlagen ----------

app.MapPut("/api/attachments/{id:guid}", async (Guid id, HttpContext ctx, AttachmentService files) =>
{
    var outcome = await files.StoreAsync(id, ctx.Request.Body, ctx.Request.Headers["X-Content-Sha256"].FirstOrDefault(), ctx.GetCaller()!);
    return outcome switch
    {
        UploadOutcome.Stored or UploadOutcome.AlreadyStored => Results.NoContent(),
        UploadOutcome.UnknownAttachment => Results.Conflict(new { error = "Bijlage nog niet bekend; eerst gegevens synchroniseren." }),
        UploadOutcome.Forbidden => Results.Forbid(),
        UploadOutcome.TooLarge => Results.StatusCode(StatusCodes.Status413PayloadTooLarge),
        _ => Results.BadRequest(new { error = "Controlecode (SHA-256) klopt niet." }),
    };
}).AddEndpointFilter(field);

app.MapGet("/api/attachments/{id:guid}", async (Guid id, HttpContext ctx, AttachmentService files) =>
{
    var file = await files.OpenAsync(id, ctx.GetCaller()!);
    return file is { } f ? Results.File(f.Path, f.ContentType) : Results.NotFound();
}).AddEndpointFilter(field);

// ---------- Aanmelden via QR-code ----------

// Pagina achter de QR-code. Het serveradres komt uit het verzoek zelf (zo klopt het ook achter een tunnel/proxy).
app.MapGet("/j/{code}", async (string code, HttpRequest req, PublicUrlService publicUrl) =>
{
    string digits = new(code.Where(char.IsDigit).ToArray());
    if (digits.Length != 6) return Results.NotFound();
    string server = await publicUrl.GetAsync() ?? $"{req.Scheme}://{req.Host}{req.PathBase}";
    return Results.Content(JoinPage.Render(server, digits), "text/html; charset=utf-8");
});

// ---------- Dronezones (LVNL via PDOK) ----------

// Openbare kaartdata, geen inlog nodig (zo kan ook de demo-modus en offline-opslag ze gebruiken).
app.MapGet("/tiles/drone/{z:int}/{x:int}/{y:int}.png", async (int z, int x, int y, DroneZoneService zones, HttpContext ctx) =>
{
    var tile = await zones.GetTileAsync(z, x, y, ctx.RequestAborted);
    if (tile is null) return Results.NotFound();
    ctx.Response.Headers.CacheControl = "public, max-age=86400";
    return Results.File(tile, "image/png");
});

app.MapGet("/api/dronezones/info", async (double lat, double lon, DroneZoneService zones, HttpContext ctx) =>
{
    var json = await zones.GetInfoAsync(lat, lon, ctx.RequestAborted);
    return json is null
        ? Results.Problem("Zone-informatie niet beschikbaar (PDOK onbereikbaar?)", statusCode: 502)
        : Results.Content(json, "application/json");
}).AddEndpointFilter(field);

// ---------- Officiële dronezones (ED-318, IenW) ----------

app.MapGet("/api/geozones", async (GeoZoneService zones, HttpContext ctx) =>
{
    var set = await zones.GetAsync();
    if (set is null) return Results.Problem("Nog geen zoneringsbestand op de server. Upload het via het dashboard.", statusCode: 404);
    ctx.Response.Headers.CacheControl = "public, max-age=3600";
    return Results.Ok(set);
});

app.MapGet("/api/geozones/info", async (GeoZoneService zones) =>
    Results.Ok(GeoZoneService.Summary(await zones.GetAsync()))).AddEndpointFilter(admin);

app.MapPost("/api/geozones", async (HttpRequest req, GeoZoneService zones) =>
{
    using var reader = new StreamReader(req.Body);
    string json = await reader.ReadToEndAsync();
    try
    {
        var set = await zones.ReplaceAsync(json);
        return Results.Ok(GeoZoneService.Summary(set));
    }
    catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
    {
        return Results.BadRequest(new { error = $"Geen geldig ED-318-zoneringsbestand: {ex.Message}" });
    }
}).AddEndpointFilter(admin);

// ---------- Luchtruim (openAIP) ----------

// Openbaar (open data met bronvermelding), zodat ook de app het offline kan bewaren.
app.MapGet("/api/airspaces", async (OpenAipService airspaces, HttpContext ctx) =>
{
    var set = await airspaces.GetAsync(ctx.RequestAborted);
    if (set is null)
        return Results.Problem("Luchtruim niet beschikbaar. Zet een openAIP-API-sleutel in data/openaip-key.txt op de server.", statusCode: 503);
    ctx.Response.Headers.CacheControl = "public, max-age=3600";
    return Results.Ok(set);
});

// ---------- Commandopost (dashboard) ----------

app.MapGet("/api/server-info", async (PublicUrlService publicUrl) =>
    Results.Ok(new { publicUrl = await publicUrl.GetAsync(), version = ServerOptions.Version })).AddEndpointFilter(admin);

app.MapGet("/api/operations", async (OperationService ops) => Results.Ok(await ops.ListAsync())).AddEndpointFilter(admin);

app.MapPost("/api/operations", async (CreateOperationRequest req, OperationService ops) =>
{
    var op = await ops.CreateAsync(req);
    return Results.Ok(new { op.Id, op.Code, op.Name });
}).AddEndpointFilter(admin);

app.MapGet("/api/operations/{id:guid}/overview", async (Guid id, OperationService ops) =>
    await ops.OverviewAsync(id) is { } o ? Results.Ok(o) : Results.NotFound()).AddEndpointFilter(admin);

// ---------- Te controleren punten (Kleurscan) ----------

// Rechtstreeks vanuit Kleurscan (JSON-lijst van treffers).
app.MapPost("/api/operations/{id:guid}/checkpoints", async (Guid id, List<CheckPointInput> items, CheckPointService cps, ISyncStore st) =>
{
    if (await st.GetAsync(id) is null) return Results.NotFound();
    return Results.Ok(await cps.CreateAsync(id, items, "Kleurscan"));
}).AddEndpointFilter(admin);

// Bestand uit het dashboard (GPX, KML, CSV of JSON export van Kleurscan).
app.MapPost("/api/operations/{id:guid}/checkpoints/import", async (Guid id, string? name, HttpRequest req, CheckPointService cps, ISyncStore st) =>
{
    if (await st.GetAsync(id) is null) return Results.NotFound();
    using var reader = new StreamReader(req.Body);
    string content = await reader.ReadToEndAsync();
    IReadOnlyList<CheckPointInput> items;
    try { items = CheckPointImport.Parse(name ?? "import", content); }
    catch (Exception ex) { return Results.BadRequest(new { error = $"Bestand niet te lezen: {ex.Message}" }); }
    if (items.Count == 0) return Results.BadRequest(new { error = "Geen punten met coördinaten gevonden in het bestand." });
    return Results.Ok(await cps.CreateAsync(id, items, $"Import {name}"));
}).AddEndpointFilter(admin);

// Status teruglezen (voor Kleurscan: welke treffers zijn gecontroleerd?).
app.MapGet("/api/operations/{id:guid}/checkpoints", async (Guid id, ISyncStore st) =>
    Results.Ok((await st.ListAsync(nameof(CheckPoint), id)).Where(r => !r.IsDeleted)
        .Select(r => SpoorJson.Deserialize<CheckPoint>(r.Json)).OrderBy(c => c.Code))).AddEndpointFilter(admin);

app.MapPost("/api/operations/{id:guid}/joincode", async (Guid id, OperationService ops) =>
    Results.Ok(new { code = await ops.RotateJoinCodeAsync(id) })).AddEndpointFilter(admin);

app.Run();

namespace Spoor.Server
{
    /// <summary>Instellingen via omgevingsvariabelen (Docker/hosting).</summary>
    public sealed class ServerOptions
    {
        public const string Version = "0.1.0";

        public required string DataDirectory { get; init; }
        public required string AdminPassword { get; init; }
        public bool GeneratedAdminPassword { get; init; }
        public bool UseMemoryStore { get; init; }
        /// <summary>Vast publiek adres (bijv. https://spoor.sosdroneteam.nl) voor de QR-code.</summary>
        public string? PublicUrl { get; init; }
        /// <summary>Metrics-adres van cloudflared (testopstelling met tunnel), om het tunneladres op te vragen.</summary>
        public string? CloudflaredMetrics { get; init; }
        /// <summary>WMS met dronezones (standaard PDOK/LVNL) en de lagen daarvan.</summary>
        public string? DroneWmsUrl { get; init; }
        public string? DroneWmsLayers { get; init; }
        /// <summary>openAIP: API-sleutel (of bestand data/openaip-key.txt) en eventueel een ander API-adres.</summary>
        public string? OpenAipKey { get; init; }
        public string? OpenAipUrl { get; init; }

        public static ServerOptions FromEnvironment(IConfiguration config)
        {
            string data = config["SPOOR_DATA"] ?? Path.Combine(AppContext.BaseDirectory, "data");
            string? password = config["SPOOR_ADMIN_PASSWORD"];
            bool generated = string.IsNullOrWhiteSpace(password);
            if (generated)
            {
                // Bewaard in de datamap zodat het na een herstart gelijk blijft.
                Directory.CreateDirectory(data);
                string file = Path.Combine(data, "admin-password.txt");
                if (File.Exists(file)) password = File.ReadAllText(file).Trim();
                else
                {
                    password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)).Replace('/', 'x').Replace('+', 'y');
                    File.WriteAllText(file, password);
                }
            }
            return new ServerOptions
            {
                DataDirectory = data,
                AdminPassword = password!,
                GeneratedAdminPassword = generated,
                UseMemoryStore = string.Equals(config["SPOOR_STORE"], "memory", StringComparison.OrdinalIgnoreCase),
                PublicUrl = config["SPOOR_PUBLIC_URL"],
                CloudflaredMetrics = config["SPOOR_CLOUDFLARED_METRICS"],
                DroneWmsUrl = config["SPOOR_DRONE_WMS"],
                DroneWmsLayers = config["SPOOR_DRONE_LAYERS"],
                OpenAipKey = config["SPOOR_OPENAIP_KEY"],
                OpenAipUrl = config["SPOOR_OPENAIP_URL"],
            };
        }
    }
}
