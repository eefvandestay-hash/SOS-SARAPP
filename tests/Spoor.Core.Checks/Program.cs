// Zelfstandige controles van Spoor.Core (zonder NuGet-testframework).
// Later om te zetten naar xUnit: elke Check(...) wordt één [Fact].
using Spoor.Core.Common;
using Spoor.Core.Domain;
using Spoor.Core.Geo;
using Spoor.Core.Sync;

int failed = 0, passed = 0;
void Check(string name, bool ok, string? detail = null)
{
    if (ok) { passed++; Console.WriteLine($"  OK    {name}"); }
    else { failed++; Console.WriteLine($"  FOUT  {name} {detail}"); }
}
bool Near(double a, double b, double tol) => Math.Abs(a - b) <= tol;

Console.WriteLine("UUIDv7");
var t0 = DateTimeOffset.UtcNow;
var ids = Enumerable.Range(0, 5).Select(i => Uuid7.NewGuid(t0.AddMilliseconds(i))).ToList();
Check("versie 7", ids[0].ToString()[14] == '7');
Check("tijdstip terug te lezen", Uuid7.GetTimestamp(ids[0]).ToUnixTimeMilliseconds() == t0.ToUnixTimeMilliseconds());
Check("sorteerbaar op tijd (string)", ids.Select(g => g.ToString()).SequenceEqual(ids.Select(g => g.ToString()).Order()));

Console.WriteLine("Geo");
var a = new GeoPosition(52.0, 6.0);
var b = new GeoPosition(52.0, 6.01);
Check("afstand 0,01° lengte op 52° ≈ 685 m", Near(GeoMath.DistanceMeters(a, b), 685, 3), $"{GeoMath.DistanceMeters(a, b):F1}");
// Vierkant van ~100 × 100 m bij Apeldoorn
double dLat = 100 / 111_195.0, dLon = 100 / (111_195.0 * Math.Cos(52.2 * Math.PI / 180));
var square = new List<GeoPosition> { new(52.2, 5.9), new(52.2, 5.9 + dLon), new(52.2 + dLat, 5.9 + dLon), new(52.2 + dLat, 5.9) };
Check("oppervlakte vierkant ≈ 1 ha", Near(GeoMath.PolygonAreaSquareMeters(square), 10_000, 50), $"{GeoMath.PolygonAreaSquareMeters(square):F0}");
Check("punt binnen", GeoMath.Contains(square, new(52.2 + dLat / 2, 5.9 + dLon / 2)));
Check("punt buiten", !GeoMath.Contains(square, new(52.21, 5.9)));

Console.WriteLine("Kansrekening");
Check("2× 50% POD = 75%", Near(Probability.CumulativePod([0.5, 0.5]), 0.75, 1e-9));
Check("coverage 1 → POD ≈ 63%", Near(Probability.PodFromCoverage(1), 0.632, 0.001));
var poas = Probability.UpdatedPoas([(0.5, 0.8), (0.5, 0.0)]);
Check("Bayes: niet-doorzochte sector wordt kansrijker", poas[1] > poas[0] && Near(poas.Sum(), 1, 1e-9), string.Join(", ", poas));
var seg = new Segment { ProbabilityOfArea = 0.4, CumulativePod = 0.5, Boundary = square };
Check("resterende kans sector", Near(seg.RemainingProbability, 0.2, 1e-9));

Console.WriteLine("Statusregels");
Check("Afgerond wint van Bezig", StatusRules.Merge(AssignmentStatus.InProgress, AssignmentStatus.Completed) == AssignmentStatus.Completed);
Check("Intrekken wint van Bezig", StatusRules.Merge(AssignmentStatus.InProgress, AssignmentStatus.Cancelled) == AssignmentStatus.Cancelled);
Check("Afgerond wint van Intrekken (werk is gedaan)", StatusRules.Merge(AssignmentStatus.Cancelled, AssignmentStatus.Completed) == AssignmentStatus.Completed);
Check("Vondst wint van Niets", StatusRules.Merge(CheckPointStatus.CheckedNothing, CheckPointStatus.CheckedClueFound) == CheckPointStatus.CheckedClueFound);
Check("Vervallen verliest van Gecontroleerd", StatusRules.Merge(CheckPointStatus.Dismissed, CheckPointStatus.CheckedNothing) == CheckPointStatus.CheckedNothing);
Check("Bevestigd wint van Niet relevant", StatusRules.Merge(ClueStatus.NotRelevant, ClueStatus.Confirmed) == ClueStatus.Confirmed);
Check("Concept → Bezig niet toegestaan", !StatusRules.CanTransition(AssignmentStatus.Draft, AssignmentStatus.InProgress));
Check("Afgerond → Bezig (heropenen) toegestaan", StatusRules.CanTransition(AssignmentStatus.Completed, AssignmentStatus.InProgress));
Check("Gedebrieft → Bezig niet toegestaan", !StatusRules.CanTransition(AssignmentStatus.Debriefed, AssignmentStatus.InProgress));

Console.WriteLine("Conflicten");
var now = DateTimeOffset.UtcNow;
var opId = Guid.NewGuid();
// Toestel ging offline met revisie 3 en rondde af; intussen zette de zoekleider instructies (revisie 4).
var serverAsg = new Assignment { OperationId = opId, Status = AssignmentStatus.InProgress, Instructions = "Let op sloot", Revision = 4, UpdatedAt = now };
var fieldAsg = new Assignment { Id = serverAsg.Id, OperationId = opId, Status = AssignmentStatus.Completed, ReportedCoveragePercent = 80, Revision = 4, UpdatedAt = now.AddMinutes(-10) };
var r1 = ConflictResolver.Resolve(serverAsg, fieldAsg, baseRevision: 3, incomingIsSearchManager: false);
Check("opdracht samengevoegd", r1.Resolution == Resolution.Merged);
Check("  status Afgerond behouden", r1.Result.Status == AssignmentStatus.Completed);
Check("  instructies zoekleider behouden", r1.Result.Instructions == "Let op sloot");
Check("  dekking uit veld behouden", r1.Result.ReportedCoveragePercent == 80);
Check("  revisie opgehoogd", r1.Result.Revision == 5);

var serverSeg = new Segment { OperationId = opId, Code = "B3", Revision = 2 };
var fieldSeg = new Segment { Id = serverSeg.Id, OperationId = opId, Code = "X", Revision = 2 };
Check("zoeker mag sector niet wijzigen", ConflictResolver.Resolve(serverSeg, fieldSeg, 2, false).Resolution == Resolution.KeepServer);
Check("zoekleider mag sector wijzigen", ConflictResolver.Resolve(serverSeg, fieldSeg, 2, true).Resolution == Resolution.AcceptIncoming);

var log = new LogEntry { OperationId = opId, Message = "Start" };
Check("nieuwe logregel geaccepteerd", ConflictResolver.Resolve<LogEntry>(null, log, 0, false).Resolution == Resolution.AcceptIncoming);
var edited = new LogEntry { Id = log.Id, OperationId = opId, Message = "Gewijzigd" };
Check("logregel wijzigen geweigerd", ConflictResolver.Resolve(log, edited, 1, false).Resolution == Resolution.KeepServer);

Console.WriteLine("Sync & JSON");
Check("alle typen geregistreerd met beleid", EntityRegistry.Registrations.Count == 14);
Check("sync-volgorde: sector vóór opdracht", EntityRegistry.Get<Segment>().Order < EntityRegistry.Get<Assignment>().Order);
Check("vermiste gemarkeerd als gevoelig", EntityRegistry.Get<MissingPerson>().IsSensitive);

var clue = new Clue { OperationId = opId, Code = "W-001", Type = ClueType.Clothing, Description = "Rode jas", Position = new(52.21, 5.95, null, 4) };
var json = SpoorJson.Serialize(clue);
var back = SpoorJson.Deserialize<Clue>(json);
Check("JSON heen en terug", back.Id == clue.Id && back.Position == clue.Position && back.Type == ClueType.Clothing);
Check("enums als tekst", json.Contains("\"Clothing\""), json);

var item = new OutboxItem { EntityId = clue.Id, BaseRevision = 1, PayloadJson = "v1" };
item.Absorb(new OutboxItem { EntityId = clue.Id, BaseRevision = 2, PayloadJson = "v2" });
Check("wachtrij voegt samen, houdt BaseRevision", item.PayloadJson == "v2" && item.BaseRevision == 1);
for (int i = 0; i < 10; i++) item.RegisterFailure("geen bereik", now, new Random(1));
Check("terugval max ~5 min", item.NextAttemptAt <= now.AddSeconds(360));

Console.WriteLine("Trackfilter");
var f = new Spoor.Core.Tracking.TrackPointFilter();
var ts = DateTimeOffset.UtcNow;
Spoor.Core.Tracking.LocationSample S(int sec, double dLatMeters, double acc = 5) =>
    new(ts.AddSeconds(sec), 52.2 + dLatMeters / 111_195.0, 5.9, null, acc);
double dist;
Check("eerste punt geaccepteerd", f.Evaluate(S(0, 0), out _) == Spoor.Core.Tracking.FilterDecision.Accepted);
Check("onnauwkeurig (50 m) geweigerd", f.Evaluate(S(5, 10, 50), out _) == Spoor.Core.Tracking.FilterDecision.RejectedInaccurate);
Check("te snel na vorige geweigerd", f.Evaluate(S(1, 10), out _) == Spoor.Core.Tracking.FilterDecision.RejectedTooSoon);
Check("1 m verplaatsing geweigerd", f.Evaluate(S(5, 1), out _) == Spoor.Core.Tracking.FilterDecision.RejectedTooClose);
Check("10 m na 5 s geaccepteerd", f.Evaluate(S(5, 10), out dist) == Spoor.Core.Tracking.FilterDecision.Accepted && Near(dist, 10, 0.5), $"{dist:F2}");
Check("sprong 500 m in 5 s geweigerd", f.Evaluate(S(10, 510), out _) == Spoor.Core.Tracking.FilterDecision.RejectedJump);
Check("stilstand: hartslagpunt na 60 s", f.Evaluate(S(66, 10), out _) == Spoor.Core.Tracking.FilterDecision.Accepted);
Check("oude meting geweigerd", f.Evaluate(S(30, 20), out _) == Spoor.Core.Tracking.FilterDecision.RejectedOutOfOrder);
Check("0,0 geweigerd", f.Evaluate(new(ts.AddSeconds(200), 0, 0), out _) == Spoor.Core.Tracking.FilterDecision.RejectedInvalid);

Console.WriteLine("Kaarttegels");
// Amsterdam Dam (52.3731, 4.8926) op zoom 15 = 16829/10768 (onafhankelijk nagerekend)
var dam = WebMercatorTiles.TileAt(52.3731, 4.8926, 15);
Check("tegel Dam z15 = 16829/10768", dam.X == 16829 && dam.Y == 10768, $"{dam.X}/{dam.Y}");
Check("z0 = één tegel", WebMercatorTiles.TileAt(52, 5, 0) == new TileId(0, 0, 0));
var area = GeoBounds.Around(square)!.Value.Expand(200);
int count = WebMercatorTiles.CountTiles(area, 12, 17);
Check("telling = opsomming", count == WebMercatorTiles.TilesFor(area, 12, 17).Count(), $"{count}");
Check("klein gebied: weinig tegels (< 100)", count is > 6 and < 100, $"{count}");

Console.WriteLine("Aanmeldlinks (QR)");
JoinLink? jl;
Check("https-link uit QR", JoinLink.TryParse("https://abc-def.trycloudflare.com/j/083563", out jl)
    && jl!.ServerUrl == "https://abc-def.trycloudflare.com" && jl.Code == "083563", jl?.ToString());
Check("app-link", JoinLink.TryParse("spoor://join?server=https%3A%2F%2Fspoor.sosdroneteam.nl&code=123456", out jl)
    && jl!.ServerUrl == "https://spoor.sosdroneteam.nl" && jl.Code == "123456", jl?.ToString());
Check("server in submap", JoinLink.TryParse("https://host.nl/spoor/j/111222", out jl) && jl!.ServerUrl == "https://host.nl/spoor");
Check("heen en terug", JoinLink.TryParse(new JoinLink("https://x.nl", "654321").ToAppUri(), out jl) && jl!.Code == "654321" && jl.ServerUrl == "https://x.nl");
Check("verkeerde code geweigerd", !JoinLink.TryParse("https://x.nl/j/12345", out _));
Check("andere link geweigerd", !JoinLink.TryParse("https://x.nl/iets/anders", out _) && !JoinLink.TryParse("ftp://x.nl/j/123456", out _) && !JoinLink.TryParse("geen link", out _));

Console.WriteLine("ED-318 zoneringsbestand");
var circle = Ed318.Circle(52.0, 5.0, 500);
Check("cirkel: 48 punten op 500 m", circle.Count == 48 && circle.All(p => Math.Abs(GeoMath.DistanceMeters(new(52.0, 5.0), p) - 500) < 2));
Check("cirkel-oppervlakte ≈ πr²", Near(GeoMath.PolygonAreaSquareMeters(circle), Math.PI * 500 * 500, Math.PI * 500 * 500 * 0.01));
string mini = """
{"type":"FeatureCollection","name":"UASGeoZones NL","metadata":{"validFrom":"2026-11-26T00:00:00Z","issued":"2026-11-18T11:12:17Z","provider":[{"text":"Ministry","lang":"en-GB"}]},
 "features":[
  {"type":"Feature","geometry":{"type":"Point","coordinates":[5.677222,53.451667],"extent":{"subType":"Circle","radius":3000.0},
   "layer":{"upper":120.0,"upperReference":"AGL","lower":0.0,"lowerReference":"AGL","uom":"m"}},
   "properties":{"identifier":"7.1","name":[{"text":"Nabijheid van vliegveld","lang":"nl-NL"}],"type":"CONDITIONAL","reason":["AIR_TRAFFIC"],
   "restrictionConditions":"UAS_CATEGORY=[SPECIFIC,CERTIFIED]","message":[{"text":"OPEN cat. verboden","lang":"nl-NL"},{"text":"OPEN prohibited","lang":"en-GB"}],
   "limitedApplicability":[{"startDateTime":"2024-01-01T00:00:00.00Z","endDateTime":"2099-12-31T23:59:59.00Z","schedule":[{"day":["MON"],"startTime":"06:00:00.00Z","endTime":"23:00:00.00Z"},{"day":["TUE"],"startTime":"06:00:00.00Z","endTime":"23:00:00.00Z"}]}]}},
  {"type":"Feature","geometry":{"type":"Polygon","coordinates":[[[6.0,53.0],[6.1,53.0],[6.1,53.1],[6.0,53.0]]],
   "layer":{"upper":120.0,"upperReference":"AGL","lower":0.0,"lowerReference":"AGL","uom":"m"}},
   "properties":{"identifier":"8.a","name":[{"text":"Waddenzee","lang":"nl-NL"}],"type":"PROHIBITED","reason":["SENSITIVE"],"restrictionConditions":"SPECIALOPERATION"}}
 ]}
""";
var zset = Ed318.Parse(mini, DateTimeOffset.UtcNow);
Check("ED-318: 2 zones, metadata", zset.Zones.Count == 2 && zset.ValidFrom?.Year == 2026 && zset.Provider == "Ministry");
var z1 = zset.Zones[0];
Check("  cirkel-zone: naam/bericht in het Nederlands", z1.Name == "Nabijheid van vliegveld" && z1.Message == "OPEN cat. verboden", z1.Message);
Check("  hoogtes en soort", z1.Lower == "grond" && z1.Upper == "120 m AGL" && z1.Kind == "airtraffic");
Check("  tijden samengevat", z1.Schedule == "ma, di 06:00–23:00 UTC", z1.Schedule);
Check("  verboden vlak, ring niet dubbel gesloten", zset.Zones[1].Kind == "prohibited" && zset.Zones[1].Polygons[0].Count == 3 && zset.Zones[1].Schedule is null);
bool threw = false;
try { Ed318.Parse("{\"type\":\"Feature\"}", DateTimeOffset.UtcNow); } catch (FormatException) { threw = true; }
Check("ander bestand geweigerd", threw);

// Het echte bestand van het ministerie, als het er is (map tests/data).
string realFile = Path.Combine(AppContext.BaseDirectory, "../../../../data/ED318zoneringsbestand.json");
if (File.Exists(realFile))
{
    var real = Ed318.Parse(File.ReadAllText(realFile), DateTimeOffset.UtcNow);
    Check("echt bestand: alle 761 zones gelezen", real.Zones.Count == 761, $"{real.Zones.Count}");
    Check("  10 verboden, 52 toestemming", real.Zones.Count(z => z.Kind == "prohibited") == 10 && real.Zones.Count(z => z.Kind == "authorization") == 52);
    Check("  Schiphol-zone aanwezig", real.Zones.Any(z => z.Name.Contains("SCHIPHOL", StringComparison.OrdinalIgnoreCase)));
    Check("  alle vlakken binnen Nederland (ruim)", real.Zones.SelectMany(z => z.Polygons).SelectMany(r => r)
        .All(p => p.Latitude is > 50.0 and < 54.5 && p.Longitude is > 2.5 and < 7.6));
}

Console.WriteLine("Zone op punt / richting");
var zsetQ = Ed318.Parse(mini, DateTimeOffset.UtcNow);
Check("punt in cirkelzone gevonden", ZoneQuery.At(zsetQ, new(53.4517, 5.6772)).Count == 1);
Check("punt erbuiten: geen zone", ZoneQuery.At(zsetQ, new(52.0, 5.0)).Count == 0);
Check("richting naar het oosten ≈ 90° (O)", Near(ZoneQuery.BearingDegrees(new(52, 5), new(52, 5.1)), 90, 0.1) && ZoneQuery.CompassText(90) == "O");
Check("richting zuidwest = ZW", ZoneQuery.CompassText(ZoneQuery.BearingDegrees(new(52, 5), new(51.9, 4.85))) == "ZW");
if (File.Exists(realFile))
{
    var realQ = Ed318.Parse(File.ReadAllText(realFile), DateTimeOffset.UtcNow);
    var atSchiphol = ZoneQuery.At(realQ, new(52.3105, 4.7683));
    Check("echt bestand: Schiphol-baan ligt in een zone", atSchiphol.Any(z => z.Name.Contains("Schiphol", StringComparison.OrdinalIgnoreCase)), string.Join(" | ", atSchiphol.Select(z => z.Name)));
    var atNorthSea = ZoneQuery.At(realQ, new(52.6, 3.5));
    Check("echt bestand: midden op de Noordzee geen zone", atNorthSea.Count == 0, string.Join(" | ", atNorthSea.Select(z => z.Name)));
}

Console.WriteLine("Kleurscan-import");
string gpx = """
<?xml version="1.0" encoding="UTF-8"?>
<gpx version="1.1" creator="Kleurscan" xmlns="http://www.topografix.com/GPX/1/1">
  <wpt lat="52.2241" lon="5.8512"><name>Treffer 1 #C62828</name><desc>score 87% DJI_0042.JPG</desc></wpt>
  <wpt lat="52.2250" lon="5.8530"><name>Treffer 2</name><desc>kleur #1e88e5 zekerheid 0.6</desc></wpt>
</gpx>
""";
var g = CheckPointImport.Parse("treffers.gpx", gpx);
Check("GPX: 2 treffers", g.Count == 2);
Check("  kleur en score herkend", g[0].ColourHex == "#C62828" && Near(g[0].Score ?? 0, 0.87, 1e-9) && g[1].ColourHex == "#1E88E5" && Near(g[1].Score ?? 0, 0.6, 1e-9), $"{g[0].ColourHex} {g[0].Score} {g[1].ColourHex} {g[1].Score}");
string kml = """
<?xml version="1.0" encoding="UTF-8"?>
<kml xmlns="http://www.opengis.net/kml/2.2"><Document>
 <Placemark><name>Rood</name><description><![CDATA[<b>Kleur</b> #FF0000]]></description><Point><coordinates>5.8512,52.2241,0</coordinates></Point></Placemark>
</Document></kml>
""";
var k = CheckPointImport.Parse("export.kml", kml);
Check("KML: lon,lat goed om", k.Count == 1 && Near(k[0].Latitude, 52.2241, 1e-9) && Near(k[0].Longitude, 5.8512, 1e-9) && k[0].ColourHex == "#FF0000");
var csv = CheckPointImport.Parse("t.csv", "naam;lat;lon;kleur;score\nA;52,2241;5,8512;c62828;87\nB;52.2250;5.8530;#1E88E5;0.5\n");
Check("CSV met ; en komma-decimalen", csv.Count == 2 && Near(csv[0].Latitude, 52.2241, 1e-9) && csv[0].ColourHex == "#C62828" && Near(csv[0].Score ?? 0, 0.87, 1e-9));
var js = CheckPointImport.Parse("t.json", "[{\"latitude\":52.1,\"longitude\":5.9,\"colourHex\":\"#00FF00\",\"score\":0.9}]");
Check("JSON-lijst", js.Count == 1 && js[0].ColourHex == "#00FF00");
Check("ongeldige punten (0,0) genegeerd", CheckPointImport.Parse("x.csv", "lat,lon\n0,0\n52,5\n").Count == 1);

Console.WriteLine();
Console.WriteLine($"{passed} geslaagd, {failed} mislukt");
return failed == 0 ? 0 : 1;
