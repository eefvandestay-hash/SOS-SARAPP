# Kleurscan → SPOOR

Kleurtreffers uit Kleurscan worden in SPOOR **te controleren punten** (codes K-001, K-002 …).
De server geeft elk punt automatisch aan een team:

1. Ligt het punt in een sector met een lopende of uitgegeven opdracht, dan krijgt **het team van die sector** het punt.
2. Anders gaat het naar het team van de **dichtstbijzijnde zoeker** (positie van de laatste 30 minuten, binnen 5 km).
3. Anders blijft het punt open. De zoekleider kiest dan in het dashboard bij **Punten** een team.

Op de telefoon ziet het team het punt met afstand en richting, bijvoorbeeld "340 m NO". Het team meldt **Onderweg**, **Niets gevonden** (met een toelichting) of **Waarneming**. Een waarneming wordt aan het punt gekoppeld.

Een treffer met dezelfde kleur binnen 10 m van een bestaand punt wordt overgeslagen. Opnieuw importeren of versturen is dus veilig.

## Route 1: exporteren en importeren (werkt meteen)

Exporteer de treffers uit Kleurscan als **GPX**, **KML**, **CSV** of **JSON**. Ga in het dashboard naar het tabblad **Punten**, klik op **Importeren…** en kies het bestand.

Wat SPOOR herkent:

| Formaat | Wat er gelezen wordt |
|---|---|
| GPX | Elke `<wpt>`: lat/lon, `<name>`, `<desc>`, `<link href>` (foto) |
| KML | Elke Placemark met een Point: naam en omschrijving |
| CSV | Kopregel met `lat`/`latitude`/`breedtegraad` en `lon`/`lng`/`longitude`/`lengtegraad`. Optioneel: `naam`, `omschrijving`, `kleur` (`#RRGGBB`), `score` (0–1 of %), `foto`. Scheidingsteken `;` of `,`; komma-decimalen mogen. |
| JSON | Lijst van `{ latitude, longitude, name, description, colourHex, score, imageReference }` |

Staat er in een naam of omschrijving een kleurcode zoals `#C62828`, of tekst als `score 87%`, dan neemt SPOOR die ook mee.

Voorbeeld CSV:

```
naam;lat;lon;kleur;score;foto
Treffer 1;52,2241;5,8512;#C62828;87;DJI_0042.JPG
```

## Route 2: rechtstreeks vanuit Kleurscan

Voeg `SpoorClient.cs` toe aan het Kleurscan-project. Het werkt met .NET 6 of nieuwer en heeft geen NuGet-pakketten nodig. Daarna kan Kleurscan het volgende:

```csharp
var spoor = new SpoorClient(serverAdres);              // zelfde adres als voor de telefoons
await spoor.LoginAsync(wachtwoordCommandopost);
var acties = await spoor.GetOperationsAsync();         // keuzelijst "Zoekactie"
var res = await spoor.SendHitsAsync(actie.Id, treffers.Select(t =>
    new SpoorHit(t.Lat, t.Lon, t.Naam, t.Bestand, t.KleurHex, t.Score, t.Bestand)));
// res.Created, res.AssignedToTeam, res.Codes

var status = await spoor.GetCheckPointsAsync(actie.Id); // terugmelding van de teams
```

Met `GetCheckPointsAsync` kan Kleurscan een treffer op de eigen kaart grijs maken zodra een team "niets gevonden" meldt, of rood bij een waarneming.

API (voor andere programma's), met `Authorization: Bearer <token>` van `POST /api/admin/login`:

- `POST /api/operations/{id}/checkpoints`: JSON-lijst met treffers
- `POST /api/operations/{id}/checkpoints/import?name=bestand.gpx`: de bestandsinhoud als body
- `GET /api/operations/{id}/checkpoints`: alle punten met status
