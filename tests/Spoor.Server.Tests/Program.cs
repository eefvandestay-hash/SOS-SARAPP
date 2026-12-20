// End-to-end: echte SPOOR-server (apart proces), twee gesimuleerde telefoons en het dashboard.
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using Spoor.Core.Domain;
using Spoor.Core.Sync;
using Spoor.Server.Tests;

int failed = 0, passed = 0;
void Check(string name, bool ok, string? detail = null)
{
    if (ok) { passed++; Console.WriteLine($"  OK    {name}"); }
    else { failed++; Console.WriteLine($"  FOUT  {name} {detail}"); }
}

// ---------- Nagebootste WMS (dronezones) ----------
int wmsPort = FreePort();
var wmsRequests = new System.Collections.Concurrent.ConcurrentQueue<string>();
var wms = new HttpListener();
wms.Prefixes.Add($"http://127.0.0.1:{wmsPort}/");
wms.Start();
byte[] fakePng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
_ = Task.Run(async () =>
{
    while (wms.IsListening)
    {
        HttpListenerContext c;
        try { c = await wms.GetContextAsync(); } catch { break; }
        string q = c.Request.Url!.Query;
        wmsRequests.Enqueue(q);
        byte[] body;
        if (c.Request.Url!.AbsolutePath.EndsWith("/airspaces"))
        {
            // Nagebootste openAIP: 2 pagina's, verschillende soorten zones.
            wmsRequests.Enqueue("openaip-key=" + c.Request.Headers["x-openaip-api-key"]);
            string sq(double lon, double lat) => $"[[[{lon},{lat}],[{lon + 0.1},{lat}],[{lon + 0.1},{lat + 0.1}],[{lon},{lat + 0.1}],[{lon},{lat}]]]";
            string item(string id, string name, int type, string lower, string geom) =>
                $"{{\"_id\":\"{id}\",\"name\":\"{name}\",\"type\":{type},\"icaoClass\":3,\"geometry\":{geom},\"lowerLimit\":{lower},\"upperLimit\":{{\"value\":30,\"unit\":6,\"referenceDatum\":2}}}}";
            const string gnd = "{\"value\":0,\"unit\":1,\"referenceDatum\":0}";
            bool page2 = q.Contains("page=2");
            string items = page2
                ? string.Join(",",
                    item("p", "EHP-TEST", 3, gnd, $"{{\"type\":\"MultiPolygon\",\"coordinates\":[{sq(5.0, 52.0)},{sq(5.5, 52.0)}]}}"),
                    item("fir", "AMSTERDAM FIR", 10, gnd, $"{{\"type\":\"Polygon\",\"coordinates\":{sq(3, 50)}}}"))
                : string.Join(",",
                    item("ctr", "SCHIPHOL CTR", 4, gnd, $"{{\"type\":\"Polygon\",\"coordinates\":{sq(4.7, 52.3)}}}"),
                    item("tma", "SCHIPHOL TMA 3", 7, "{\"value\":55,\"unit\":6,\"referenceDatum\":2}", $"{{\"type\":\"Polygon\",\"coordinates\":{sq(4.5, 52.1)}}}"),
                    item("r", "EHR-TEST", 1, "{\"value\":500,\"unit\":1,\"referenceDatum\":1}", $"{{\"type\":\"Polygon\",\"coordinates\":{sq(6.0, 52.5)}}}"));
            c.Response.ContentType = "application/json";
            body = System.Text.Encoding.UTF8.GetBytes($"{{\"totalPages\":2,\"page\":{(page2 ? 2 : 1)},\"items\":[{items}]}}");
        }
        else if (q.Contains("REQUEST=GetMap")) { c.Response.ContentType = "image/png"; body = fakePng; }
        else { c.Response.ContentType = "application/json"; body = System.Text.Encoding.UTF8.GetBytes("{\"type\":\"FeatureCollection\",\"features\":[{\"type\":\"Feature\",\"properties\":{\"naam\":\"CTR Schiphol\"}}]}"); }
        await c.Response.OutputStream.WriteAsync(body);
        c.Response.Close();
    }
});

// ---------- Server starten ----------
string target = args.Length > 0 ? args[0] : throw new ArgumentException("Pad naar Spoor.Server.dll of URL van een draaiende server ontbreekt");
bool external = target.StartsWith("http", StringComparison.OrdinalIgnoreCase); // bestaande server gebruiken (handmatig testen)
string serverDll = target;
int port = external ? new Uri(target).Port : FreePort();
string dataDir = Path.Combine(Path.GetTempPath(), "spoor-test-" + Guid.NewGuid().ToString("N"));
string adminPassword = Environment.GetEnvironmentVariable("SPOOR_TEST_PASSWORD") ?? "test-wachtwoord-123";

var psi = new ProcessStartInfo("dotnet", $"\"{serverDll}\" --urls http://127.0.0.1:{port}")
{
    RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
};
psi.Environment["SPOOR_DATA"] = dataDir;
psi.Environment["SPOOR_ADMIN_PASSWORD"] = adminPassword;
psi.Environment["SPOOR_PUBLIC_URL"] = "https://spoor.test";
psi.Environment["SPOOR_DRONE_WMS"] = $"http://127.0.0.1:{wmsPort}/wms";
psi.Environment["SPOOR_OPENAIP_URL"] = $"http://127.0.0.1:{wmsPort}/api";
psi.Environment["SPOOR_OPENAIP_KEY"] = "test-sleutel";
psi.Environment["SPOOR_STORE"] = Environment.GetEnvironmentVariable("SPOOR_TEST_STORE") ?? "memory";
using var server = external ? Process.GetCurrentProcess() : Process.Start(psi)!;
var serverLog = new System.Text.StringBuilder();
server.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (serverLog) serverLog.AppendLine(e.Data); };
server.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (serverLog) serverLog.AppendLine(e.Data); };
if (!external) { server.BeginOutputReadLine(); server.BeginErrorReadLine(); }

var baseUri = external ? new Uri(target.TrimEnd('/') + "/") : new Uri($"http://127.0.0.1:{port}/");
HttpClient NewHttp() => new() { BaseAddress = baseUri, Timeout = TimeSpan.FromSeconds(20) };

try
{
    using var probe = NewHttp();
    for (int i = 0; i < 100; i++)
    {
        try { if ((await probe.GetAsync("api/health")).IsSuccessStatusCode) break; } catch (HttpRequestException) { }
        await Task.Delay(200);
    }

    // ---------- Dashboard: inloggen en actie aanmaken ----------
    Console.WriteLine("Commandopost");
    using var adminHttp = NewHttp();
    var bad = await adminHttp.PostAsJsonAsync("api/admin/login", new AdminLoginRequest("fout"), SpoorJson.Options);
    Check("verkeerd wachtwoord geweigerd", bad.StatusCode == HttpStatusCode.Unauthorized);
    var login = await (await adminHttp.PostAsJsonAsync("api/admin/login", new AdminLoginRequest(adminPassword), SpoorJson.Options))
        .Content.ReadFromJsonAsync<AdminLoginResponse>(SpoorJson.Options);
    Check("beheerder ingelogd", login?.Token is { Length: > 20 });
    adminHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.Token);

    var noAuth = await NewHttp().GetAsync("api/operations");
    Check("acties zonder token geweigerd", noAuth.StatusCode == HttpStatusCode.Unauthorized);

    var created = await (await adminHttp.PostAsJsonAsync("api/operations",
        new CreateOperationRequest("Oefening Hoog Soeren", null, WithDemoData: true), SpoorJson.Options))
        .Content.ReadFromJsonAsync<CreatedOp>(SpoorJson.Options);
    var ops = await adminHttp.GetFromJsonAsync<List<OperationSummary>>("api/operations", SpoorJson.Options);
    var op = ops!.Single(o => o.Id == created!.Id);
    Check("actie aangemaakt met 6-cijferige code", op.JoinCode is { Length: 6 }, op.JoinCode);

    // ---------- QR-code ----------
    Console.WriteLine("QR-aanmelden");
    if (!external)
    {
        var info = await adminHttp.GetFromJsonAsync<System.Text.Json.JsonElement>("api/server-info");
        Check("publiek serveradres bekend", info.GetProperty("publicUrl").GetString() == "https://spoor.test");
    }
    var page = await NewHttp().GetAsync($"j/{op.JoinCode}");
    string html = await page.Content.ReadAsStringAsync();
    Check("QR-pagina opent zonder inloggen", page.IsSuccessStatusCode && page.Content.Headers.ContentType?.MediaType == "text/html");
    var expectedServer = external ? baseUri.ToString().TrimEnd('/') : "https://spoor.test";
    Check("QR-pagina bevat app-link met server en code",
        html.Contains(System.Net.WebUtility.HtmlEncode(new JoinLink(expectedServer, op.JoinCode!).ToAppUri())), expectedServer);
    Check("QR-pagina toont code", html.Contains($"{op.JoinCode![..3]} {op.JoinCode[3..]}"));
    Check("ongeldige QR-link geeft 404", (await NewHttp().GetAsync("j/12345")).StatusCode == HttpStatusCode.NotFound);

    // ---------- Dronezones ----------
    if (!external)
    {
        Console.WriteLine("Dronezones");
        using var anon = NewHttp();
        var tile = await anon.GetAsync("tiles/drone/15/16829/10768.png");
        var tileBytes = await tile.Content.ReadAsByteArrayAsync();
        Check("tegel via server, zonder inloggen", tile.IsSuccessStatusCode && tile.Content.Headers.ContentType?.MediaType == "image/png" && tileBytes.SequenceEqual(fakePng));

        var getMap = wmsRequests.LastOrDefault(q => q.Contains("REQUEST=GetMap")) ?? "";
        var bboxText = System.Web.HttpUtility.ParseQueryString(getMap)["BBOX"] ?? "";
        var bb = bboxText.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        // Terugrekenen naar graden: de Dam (52.3731, 4.8926) moet in deze tegel liggen.
        static double Lon(double x) => x / 20037508.342789244 * 180;
        static double Lat(double y) => Math.Atan(Math.Sinh(y / 20037508.342789244 * Math.PI)) * 180 / Math.PI;
        Check("juiste kaartvak opgevraagd (Dam valt in tegel)", bb.Length == 4
            && Lon(bb[0]) < 4.8926 && 4.8926 < Lon(bb[2]) && Lat(bb[1]) < 52.3731 && 52.3731 < Lat(bb[3]), bboxText);
        Check("WMS-verzoek met lagen en EPSG:3857", getMap.Contains("CRS=EPSG:3857") && getMap.Contains("LAYERS=luchtvaartgebieden%2Clandingsite"), getMap);

        int before = wmsRequests.Count;
        await anon.GetAsync("tiles/drone/15/16829/10768.png");
        Check("tweede keer uit opslag (geen nieuw WMS-verzoek)", wmsRequests.Count == before);
        Check("zoom buiten bereik → 404", (await anon.GetAsync("tiles/drone/3/1/1.png")).StatusCode == HttpStatusCode.NotFound);

        var infoResp = await adminHttp.GetAsync("api/dronezones/info?lat=52.31&lon=4.76");
        var infoJson = await infoResp.Content.ReadAsStringAsync();
        Check("zone-informatie bij klik", infoResp.IsSuccessStatusCode && infoJson.Contains("CTR Schiphol"), infoJson);
        Check("  vraagt het punt in het midden op", wmsRequests.Any(q => q.Contains("REQUEST=GetFeatureInfo") && q.Contains("I=50") && q.Contains("QUERY_LAYERS=")));
        Check("zone-informatie vereist inloggen", (await anon.GetAsync("api/dronezones/info?lat=52.31&lon=4.76")).StatusCode == HttpStatusCode.Unauthorized);
    }

    // ---------- Officiële dronezones (ED-318) ----------
    string edFile = Path.Combine(AppContext.BaseDirectory, "../../../../data/ED318zoneringsbestand.json");
    if (!external && File.Exists(edFile))
    {
        Console.WriteLine("Dronezones (ED-318)");
        using var anon3 = NewHttp();
        Check("nog geen zones → 404", (await anon3.GetAsync("api/geozones")).StatusCode == HttpStatusCode.NotFound);
        var noAuthUp = await anon3.PostAsync("api/geozones", new StringContent("{}"));
        Check("uploaden vereist zoekleider", noAuthUp.StatusCode == HttpStatusCode.Unauthorized);
        var badUp = await adminHttp.PostAsync("api/geozones", new StringContent("{\"type\":\"iets anders\"}"));
        Check("verkeerd bestand geweigerd", badUp.StatusCode == HttpStatusCode.BadRequest);
        var up = await adminHttp.PostAsync("api/geozones", new StreamContent(File.OpenRead(edFile)));
        var summary = await up.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Check("echt zoneringsbestand geüpload: 761 zones", up.IsSuccessStatusCode && summary.GetProperty("count").GetInt32() == 761, await up.Content.ReadAsStringAsync());
        var gz = new HttpRequestMessage(HttpMethod.Get, "api/geozones");
        gz.Headers.AcceptEncoding.ParseAdd("gzip");
        var gzResp = await anon3.SendAsync(gz);
        long compressed = (await gzResp.Content.ReadAsByteArrayAsync()).Length;
        Check("zones gecomprimeerd verstuurd", gzResp.Content.Headers.ContentEncoding.Contains("gzip"), $"{compressed / 1024} kB");
        var zonesSet = await anon3.GetFromJsonAsync<Spoor.Core.Geo.GeoZoneSet>("api/geozones", SpoorJson.Options);
        Check("app/dashboard krijgen 761 zones zonder inloggen", zonesSet!.Zones.Count == 761);
        Console.WriteLine($"        (gecomprimeerd {compressed / 1024} kB)");
    }

    // ---------- Luchtruim (openAIP) ----------
    if (!external)
    {
        Console.WriteLine("Luchtruim (openAIP)");
        using var anon2 = NewHttp();
        var set = await anon2.GetFromJsonAsync<AirspaceSet>("api/airspaces", SpoorJson.Options);
        var names = set!.Items.Select(i => i.Name).ToList();
        Check("luchtruim zonder inloggen op te halen", set.Items.Count > 0, string.Join(", ", names));
        Check("API-sleutel meegestuurd", wmsRequests.Contains("openaip-key=test-sleutel"));
        Check("beide pagina's opgehaald (CTR en verboden gebied)", names.Contains("SCHIPHOL CTR") && names.Contains("EHP-TEST"), string.Join(", ", names));
        Check("hoog beginnende TMA en FIR weggelaten", !names.Contains("SCHIPHOL TMA 3") && !names.Contains("AMSTERDAM FIR"));
        var ctr = set.Items.Single(i => i.Name == "SCHIPHOL CTR");
        Check("CTR: type, ondergrens GND, bovengrens FL030", ctr.Kind == "ctr" && ctr.Lower == "GND" && ctr.Upper == "FL030" && ctr.IcaoClass == "D", $"{ctr.Kind} {ctr.Lower} {ctr.Upper} {ctr.IcaoClass}");
        Check("coördinaten als lat/lon (niet omgedraaid)", ctr.Polygons[0][0] == new Spoor.Core.Geo.GeoPosition(52.3, 4.7));
        Check("MultiPolygon → 2 vlakken", set.Items.Single(i => i.Name == "EHP-TEST").Polygons.Count == 2);
        var r = set.Items.Single(i => i.Name == "EHR-TEST");
        Check("beperkt gebied met 500 ft MSL", r.Kind == "restricted" && r.Lower == "500 ft MSL", r.Lower);
        int calls = wmsRequests.Count(q => q.StartsWith("openaip-key"));
        await anon2.GetFromJsonAsync<AirspaceSet>("api/airspaces", SpoorJson.Options);
        Check("tweede keer uit opslag (geen nieuwe openAIP-aanvraag)", wmsRequests.Count(q => q.StartsWith("openaip-key")) == calls);
    }

    // ---------- Telefoons aanmelden ----------
    Console.WriteLine("Aanmelden");
    var deviceA = Guid.NewGuid();
    var deviceB = Guid.NewGuid();
    using var httpA = NewHttp();
    using var httpB = NewHttp();
    var wrong = await SyncClient.JoinAsync(httpA, new JoinRequest("000000" == op.JoinCode ? "111111" : "000000", "Eef", null, deviceA, "Android", "0.1"));
    Check("onjuiste code geweigerd", wrong is null);
    var joinA = await SyncClient.JoinAsync(httpA, new JoinRequest(op.JoinCode!, "Eef", "Bravo-2", deviceA, "Android", "0.1"));
    var joinB = await SyncClient.JoinAsync(httpB, new JoinRequest($"{op.JoinCode![..3]} {op.JoinCode[3..]}", "Sam", null, deviceB, "iOS", "0.1"));
    Check("telefoon A aangemeld", joinA is not null && joinA.OperationId == op.Id);
    Check("telefoon B aangemeld (code met spatie)", joinB is not null);

    var localA = new MemoryLocalStore();
    var localB = new MemoryLocalStore();
    var syncA = new SyncClient(httpA, localA) { DeviceId = deviceA, MemberId = joinA!.MemberId, OperationId = op.Id, AppVersion = "0.1" };
    var syncB = new SyncClient(httpB, localB) { DeviceId = deviceB, MemberId = joinB!.MemberId, OperationId = op.Id, AppVersion = "0.1" };
    syncA.SetToken(joinA.Token);
    syncB.SetToken(joinB.Token);

    var rejoin = await SyncClient.JoinAsync(httpA, new JoinRequest(op.JoinCode, "Eef v.d. S", "Bravo-2", deviceA, "Android", "0.1"));
    Check("zelfde toestel opnieuw aangemeld = zelfde lid", rejoin?.MemberId == joinA.MemberId);
    syncA.SetToken(rejoin!.Token);

    // ---------- Eerste sync ----------
    Console.WriteLine("Eerste sync");
    var r1 = await syncA.SyncOnceAsync();
    await syncB.SyncOnceAsync();
    Check("A sync gelukt", r1.Outcome == SyncOutcome.Success, r1.Message);
    Check("A heeft 4 sectoren en 4 opdrachten", localA.All<Segment>().Count == 4 && localA.All<Assignment>().Count == 4);
    var teamA = localA.All<TeamMembership>().FirstOrDefault(m => m.MemberId == joinA.MemberId)?.TeamId;
    var teamB = localB.All<TeamMembership>().FirstOrDefault(m => m.MemberId == joinB.MemberId)?.TeamId;
    Check("A en B automatisch in (verschillende) teams", teamA is not null && teamB is not null && teamA != teamB);

    // ---------- Zoeken: opdracht starten, track, waarneming met foto ----------
    Console.WriteLine("Veldwerk A");
    var opd = localA.All<Assignment>().First(a => a.TeamId == teamA);
    opd.Status = AssignmentStatus.InProgress;
    opd.StartedAt = DateTimeOffset.UtcNow;
    opd.Touch(joinA.MemberId);
    localA.Save(opd);

    var track = new Track { OperationId = op.Id, MemberId = joinA.MemberId, DeviceId = deviceA, AssignmentId = opd.Id, TeamId = teamA };
    localA.Save(track);
    var t0 = DateTimeOffset.UtcNow.AddMinutes(-10);
    for (int i = 0; i < 2500; i++)
        localA.AddPoint(new TrackPoint { TrackId = track.Id, Sequence = i, Timestamp = t0.AddSeconds(i * 2), Latitude = 52.2245 - i * 0.000002, Longitude = 5.8510, AccuracyMeters = 5 });

    var photo = RandomNumberGenerator.GetBytes(50_000);
    var clue = new Clue { OperationId = op.Id, Code = "W-01-AA", Type = ClueType.Clothing, Description = "Rode jas", Position = new(52.2240, 5.8512, null, 4), ReportedByMemberId = joinA.MemberId, AssignmentId = opd.Id };
    localA.Save(clue);
    var att = new Attachment { OperationId = op.Id, OwnerType = nameof(Clue), OwnerId = clue.Id, FileName = "x.jpg", SizeBytes = photo.Length, Sha256 = Convert.ToHexString(SHA256.HashData(photo)).ToLowerInvariant() };
    localA.Save(att);
    localA.AddFile(att.Id, photo);

    var r2 = await syncA.SyncOnceAsync();
    Check("wijzigingen verstuurd", r2.Outcome == SyncOutcome.Success && r2.Pushed >= 4, $"{r2.Outcome} pushed={r2.Pushed} {r2.Message}");
    Check("2500 GPS-punten verstuurd (in 2 batches)", r2.PointsSent == 2500, $"{r2.PointsSent}");
    Check("foto geüpload", r2.Uploaded == 1 && localA.IsUploaded(att.Id), $"{r2.Uploaded}");
    Check("wachtrij leeg", localA.OutboxCount == 0, $"{localA.OutboxCount}");

    await syncA.SyncOnceAsync();
    Check("foto-metadata kreeg serveradres", localA.Get<Attachment>(att.Id)?.RemoteUri is not null);

    var photoBack = await syncA_Get(httpA, $"api/attachments/{att.Id}");
    Check("foto terug te halen en identiek", photoBack is not null && photoBack.SequenceEqual(photo));

    var overview = await adminHttp.GetFromJsonAsync<OperationOverview>($"api/operations/{op.Id}/overview", SpoorJson.Options);
    Check("commandopost ziet live positie van A", overview!.Positions.Any(p => p.MemberId == joinA.MemberId && p.Name == "Eef v.d. S"));
    Check("commandopost ziet track (vereenvoudigd)", overview.Tracks.Any(t => t.TrackId == track.Id && t.Points.Count is > 100 and <= 601));
    Check("commandopost ziet waarneming", overview.Clues.Any(c => c.Id == clue.Id));
    Check("opdracht staat op Bezig", overview.Assignments.Single(a => a.Id == opd.Id).Status == AssignmentStatus.InProgress);

    await syncB.SyncOnceAsync();
    Check("B ziet waarneming van A", localB.Get<Clue>(clue.Id) is not null);

    // ---------- Punten opnieuw versturen (verbinding viel weg vóór bevestiging) ----------
    localA.ForgetPointConfirmations();
    var r3 = await syncA.SyncOnceAsync();
    overview = await adminHttp.GetFromJsonAsync<OperationOverview>($"api/operations/{op.Id}/overview", SpoorJson.Options);
    Check("dubbel versturen geeft geen dubbele punten", r3.Outcome == SyncOutcome.Success && overview!.Tracks.Single(t => t.TrackId == track.Id).Points[^1][0] == Math.Round(52.2245 - 2499 * 0.000002, 6));

    // ---------- Kleurscan: te controleren punten ----------
    Console.WriteLine("Kleurscan-controlepunten");
    var segA = localA.Get<Segment>(opd.SegmentId)!;
    var (cLat, cLon) = Spoor.Core.Geo.GeoMath.Centroid(segA.Boundary);
    string gpxImport = $$"""
        <?xml version="1.0"?><gpx version="1.1" xmlns="http://www.topografix.com/GPX/1/1">
          <wpt lat="{{cLat.ToString(System.Globalization.CultureInfo.InvariantCulture)}}" lon="{{cLon.ToString(System.Globalization.CultureInfo.InvariantCulture)}}"><name>Treffer #C62828</name><desc>score 91% DJI_0042.JPG</desc></wpt>
          <wpt lat="53.2194" lon="6.5665"><name>Ver weg #1E88E5</name></wpt>
        </gpx>
        """;
    var imp = await adminHttp.PostAsync($"api/operations/{op.Id}/checkpoints/import?name=treffers.gpx", new StringContent(gpxImport));
    var impRes = await imp.Content.ReadFromJsonAsync<CheckPointImportResult>(SpoorJson.Options);
    Check("GPX van Kleurscan geïmporteerd: 2 punten", imp.IsSuccessStatusCode && impRes!.Created == 2, await imp.Content.ReadAsStringAsync());
    var imp2 = await (await adminHttp.PostAsync($"api/operations/{op.Id}/checkpoints/import?name=treffers.gpx", new StringContent(gpxImport)))
        .Content.ReadFromJsonAsync<CheckPointImportResult>(SpoorJson.Options);
    Check("zelfde bestand nogmaals: dubbele overgeslagen", imp2!.Created == 0 && imp2.Skipped == 2);
    var api = await adminHttp.PostAsJsonAsync($"api/operations/{op.Id}/checkpoints",
        new[] { new CheckPointInput(52.30, 4.75, "Direct uit Kleurscan", null, "#00FF00", 0.8, "IMG_7.JPG") }, SpoorJson.Options);
    Check("rechtstreeks via API (Kleurscan-koppeling)", api.IsSuccessStatusCode);

    var cps = await adminHttp.GetFromJsonAsync<List<CheckPoint>>($"api/operations/{op.Id}/checkpoints", SpoorJson.Options);
    var inSector = cps!.Single(c => c.MatchedColourHex == "#C62828");
    var far = cps.Single(c => c.MatchedColourHex == "#1E88E5");
    Check("punt in sector → team dat daar zoekt", inSector.AssignedTeamId == teamA && inSector.Status == CheckPointStatus.Assigned, $"{inSector.AssignedTeamId} {inSector.Status}");
    Check("  kleur, score en foto meegenomen", inSector.MatchScore is > 0.9 and < 0.92 && inSector.Description!.Contains("DJI_0042"));
    Check("punt ver weg → open voor zoekleider", far.AssignedTeamId is null && far.Status == CheckPointStatus.Open);
    Check("codes K-001…", cps.Select(c => c.Code).OrderBy(c => c).First() == "K-001");

    await syncA.SyncOnceAsync();
    var cpOnPhone = localA.Get<CheckPoint>(inSector.Id)!;
    Check("telefoon A heeft het controlepunt", cpOnPhone.Code == inSector.Code);
    cpOnPhone.Status = CheckPointStatus.CheckedNothing;
    cpOnPhone.CheckedAt = DateTimeOffset.UtcNow;
    cpOnPhone.CheckedByMemberId = joinA.MemberId;
    cpOnPhone.Touch(joinA.MemberId);
    localA.Save(cpOnPhone);
    await syncA.SyncOnceAsync();
    var after = (await adminHttp.GetFromJsonAsync<List<CheckPoint>>($"api/operations/{op.Id}/checkpoints", SpoorJson.Options))!.Single(c => c.Id == inSector.Id);
    Check("team meldt 'niets gevonden' → Kleurscan/dashboard zien status", after.Status == CheckPointStatus.CheckedNothing && after.CheckedByMemberId == joinA.MemberId);

    // ---------- Conflict: A rondt offline af, zoekleider past intussen instructies aan ----------
    Console.WriteLine("Conflicten");
    var offlineEdit = localA.Get<Assignment>(opd.Id)!;
    offlineEdit.Status = AssignmentStatus.Completed;
    offlineEdit.CompletedAt = DateTimeOffset.UtcNow;
    offlineEdit.ReportedCoveragePercent = 85;
    offlineEdit.Touch(joinA.MemberId, DateTimeOffset.UtcNow.AddMinutes(-2)); // gebeurde vóór de wijziging van de zoekleider
    localA.Save(offlineEdit);

    var serverCopy = overview!.Assignments.Single(a => a.Id == opd.Id);
    serverCopy.Instructions = "LET OP: ook de bosrand meenemen";
    int baseRev = serverCopy.Revision;
    serverCopy.Touch(Guid.Empty);
    var adminPush = await AdminPushAsync(adminHttp, serverCopy, baseRev);
    Check("zoekleider wijzigt opdracht", adminPush.Results.Single().Status == ChangeResultStatus.Accepted, adminPush.Results.Single().Reason);

    var r4 = await syncA.SyncOnceAsync();
    var merged = localA.Get<Assignment>(opd.Id)!;
    Check("conflict samengevoegd", r4.Merged == 1, $"merged={r4.Merged}");
    Check("  status Afgerond van A blijft", merged.Status == AssignmentStatus.Completed);
    Check("  instructie van zoekleider blijft", merged.Instructions == "LET OP: ook de bosrand meenemen");
    Check("  dekking van A blijft", merged.ReportedCoveragePercent == 85);

    // ---------- Rechten ----------
    Console.WriteLine("Rechten");
    var seg = localB.All<Segment>().First();
    string oldCode = seg.Code;
    seg.Code = "GEHACKT";
    seg.Touch(joinB.MemberId);
    localB.Save(seg);
    var r5 = await syncB.SyncOnceAsync();
    Check("zoeker kan sector niet wijzigen", r5.Rejected == 1 && localB.Get<Segment>(seg.Id)!.Code == oldCode, $"{r5.Rejected} {localB.Get<Segment>(seg.Id)?.Code}");

    var person = new MissingPerson { OperationId = op.Id, DisplayName = "Jan (78)", Category = LostPersonCategory.Dementia, ClothingColoursHex = ["#C62828"] };
    var pPush = await AdminPushAsync(adminHttp, person, 0);
    Check("zoekleider legt vermiste vast", pPush.Results.Single().Status == ChangeResultStatus.Accepted);
    await syncB.SyncOnceAsync();
    Check("zoeker krijgt geen persoonsgegevens vermiste", localB.All<MissingPerson>().Count == 0);

    var fake = new SyncClient(NewHttp(), new MemoryLocalStore()) { OperationId = op.Id };
    fake.SetToken("verzonnen-token");
    Check("onbekend token → opnieuw aanmelden", (await fake.SyncOnceAsync()).Outcome == SyncOutcome.Unauthorized);

    // ---------- Grote hoeveelheid (pagineren) ----------
    Console.WriteLine("Volume");
    for (int i = 0; i < 700; i++)
        localA.Save(new LogEntry { OperationId = op.Id, MemberId = joinA.MemberId, Category = LogCategory.Note, Message = $"Notitie {i}" });
    var r6 = await syncA.SyncOnceAsync();
    var r7 = await syncB.SyncOnceAsync();
    Check("700 logregels verstuurd (in porties)", r6.Pushed >= 700, $"{r6.Pushed}");
    Check("B haalt alles op (meerdere pagina's)", localB.All<LogEntry>().Count(l => l.Message.StartsWith("Notitie")) == 700, $"{localB.All<LogEntry>().Count}");

    // ---------- Foto met verkeerde controlecode ----------
    var att2 = new Attachment { OperationId = op.Id, OwnerType = nameof(Clue), OwnerId = clue.Id, FileName = "y.jpg", Sha256 = new string('0', 64) };
    localA.Save(att2);
    await syncA.SyncOnceAsync();
    var putBad = new HttpRequestMessage(HttpMethod.Put, $"api/attachments/{att2.Id}") { Content = new ByteArrayContent(photo) };
    var badResp = await httpA.SendAsync(putBad);
    Check("foto met afwijkende controlecode geweigerd", badResp.StatusCode == HttpStatusCode.BadRequest, badResp.StatusCode.ToString());

    // ---------- Raden van codes afremmen ----------
    Console.WriteLine("Beveiliging");
    using var guesser = NewHttp();
    bool limited = false;
    for (int i = 0; i < 15 && !limited; i++)
    {
        try { await SyncClient.JoinAsync(guesser, new JoinRequest($"{i:000000}", "X", null, Guid.NewGuid(), "Android", "0.1")); }
        catch (InvalidOperationException) { limited = true; }
    }
    Check("veel aanmeldpogingen worden afgeremd", limited);
}
catch (Exception ex)
{
    failed++;
    Console.WriteLine($"  FOUT  onverwacht: {ex}");
}
finally
{
    if (!external) try { server.Kill(entireProcessTree: true); } catch { }
    try { wms.Stop(); } catch { }
    if (failed > 0) { Console.WriteLine("--- serverlog ---"); lock (serverLog) Console.WriteLine(serverLog.ToString()); }
    try { Directory.Delete(dataDir, true); } catch { }
}

Console.WriteLine();
Console.WriteLine($"{passed} geslaagd, {failed} mislukt");
return failed == 0 ? 0 : 1;

static async Task<PushResponse> AdminPushAsync(HttpClient http, Spoor.Core.Common.Entity e, int baseRevision)
{
    var reg = EntityRegistry.Get(e.GetType());
    var req = new PushRequest(Guid.Empty, Guid.Empty, "dashboard",
        [new ChangeEnvelope(reg.Name, e.Id, (e as Spoor.Core.Common.OperationEntity)?.OperationId, baseRevision, ChangeKind.Upsert,
            SpoorJson.Serialize<object>(e), e.UpdatedAt)], []);
    var resp = await http.PostAsJsonAsync("api/sync/push", req, SpoorJson.Options);
    resp.EnsureSuccessStatusCode();
    return (await resp.Content.ReadFromJsonAsync<PushResponse>(SpoorJson.Options))!;
}

static async Task<byte[]?> syncA_Get(HttpClient http, string url)
{
    var r = await http.GetAsync(url);
    return r.IsSuccessStatusCode ? await r.Content.ReadAsByteArrayAsync() : null;
}

static int FreePort()
{
    var l = new TcpListener(IPAddress.Loopback, 0);
    l.Start();
    int p = ((IPEndPoint)l.LocalEndpoint).Port;
    l.Stop();
    return p;
}

record CreatedOp(Guid Id, string Code, string Name);
