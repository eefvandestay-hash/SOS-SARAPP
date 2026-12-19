# SPOOR – Datamodel en offline sync

`Spoor.Core` is een .NET 8-bibliotheek **zonder NuGet-afhankelijkheden**. Dezelfde klassen gebruiken:

- **SPOOR-app** (.NET MAUI, Android/iOS): lokaal in SQLite
- **Backend** (ASP.NET Core): PostgreSQL/PostGIS
- **Kleurscan** (WPF): om controlepunten aan te maken en kledingkleuren op te halen

Code-identifiers zijn Engels (internationale SAR-termen zoals Segment, POA en POD). Documentatie en teksten in de app zijn Nederlands.

## Overzicht

```mermaid
erDiagram
    Operation ||--o| MissingPerson : "vermiste"
    Operation ||--o{ KeyLocation : "LKP / PLS / IPP / CP"
    Operation ||--o{ Segment : "sectoren"
    Operation ||--o{ Team : "teams"
    Team ||--o{ TeamMembership : ""
    Member ||--o{ TeamMembership : ""
    Member ||--o{ Device : "toestellen"
    Segment ||--o{ Assignment : "opdrachten"
    Team ||--o{ Assignment : ""
    Assignment ||--o{ Track : "tracks"
    Member ||--o{ Track : ""
    Track ||--o{ TrackPoint : "GPS-punten"
    Assignment ||--o{ Clue : "waarnemingen"
    Operation ||--o{ CheckPoint : "te controleren"
    CheckPoint |o--o| Clue : "resultaat"
    Clue ||--o{ Attachment : "foto's"
    Operation ||--o{ LogEntry : "logboek"
```

| Entiteit | NL | Wie maakt/wijzigt | Conflictbeleid |
|---|---|---|---|
| `Member` | Lid | Beheer (server) | ServerWins |
| `Device` | Toestel | Toestel zelf | LastWriterWins |
| `Operation` | Zoekactie | Zoekleider | ServerWins |
| `MissingPerson` 🔒 | Vermiste | Zoekleider | ServerWins |
| `KeyLocation` | Sleutellocatie | Zoekleider | ServerWins |
| `Segment` | Sector | Zoekleider | ServerWins |
| `Team` | Team | Zoekleider | ServerWins |
| `TeamMembership` | Teamindeling | Zoekleider/teamleider | LastWriterWins |
| `Assignment` | Opdracht | Zoekleider maakt aan, team werkt status bij | **StatusProgression** |
| `Track` | Track | Toestel | LastWriterWins |
| `TrackPoint` | GPS-punt | Toestel | Alleen toevoegen (batches) |
| `Clue` | Waarneming | Zoeker meldt, zoekleider beoordeelt | **StatusProgression** |
| `CheckPoint` | Controlepunt | Kleurscan/zoekleider, team handelt af | **StatusProgression** |
| `Attachment` | Bijlage | Toestel | AppendOnly |
| `LogEntry` | Logboekregel | Iedereen | AppendOnly |

🔒 = `[Sensitive]` (AVG): versleuteld op het toestel, alleen zichtbaar voor zoekleiders en teamleiders, verwijderen na de bewaartermijn.

## Principes voor offline eerst

1. **Id's worden op het toestel gemaakt (UUIDv7).** Een zoeker kan offline een waarneming met foto's aanmaken en koppelen. Er hoeft niets op de server te wachten.
2. **Elke wijziging gaat in een wachtrij.** De wijziging en het `OutboxItem` worden in **één SQLite-transactie** opgeslagen. Als de app crasht of de batterij leeg raakt, gaat er niets verloren.
3. **Veldgegevens worden zoveel mogelijk alleen toegevoegd.** GPS-punten, logboek en bijlagen worden nooit gewijzigd. Daarom ontstaan daar geen conflicten.
4. **De server is scheidsrechter.** Een toestel stuurt `BaseRevision` mee. Bij een verschil beslist `ConflictResolver` en neemt het toestel de uitkomst over.
5. **Status gaat alleen vooruit.** Een offline afgeronde opdracht of gemelde vondst kan nooit terugvallen (`StatusRules`):
   - Afgerond wint van Bezig.
   - Intrekken wint van Bezig, maar **niet** van Afgerond, want gedaan zoekwerk blijft in het verslag.
   - "Waarneming gemaakt" wint van "niets gevonden".
6. **Foto's worden apart verstuurd.** Eerst gaan de gegevens over (klein, ook bij slecht bereik), daarna pas het bestand, bij voorkeur via wifi. De SHA-256-hash borgt de integriteit (bewijswaarde).
7. **De volgorde klopt altijd.** `SyncPolicy.Order` zorgt dat sector en team aankomen vóór de opdracht, en de opdracht vóór de waarneming.

## Sync-cyclus (toestel)

```
elke 30 s bij bereik, direct bij een nieuwe waarneming, en bij terugkeer van verbinding:
  1. PUSH  wachtrij (gesorteerd op SyncOrder, dan Id)   → PushRequest
           + GPS-punten na LastConfirmedSequence (max ~2000 per track)
  2. verwerk PushResponse:
           Accepted   → uit wachtrij, revisie/volgnummer opslaan
           Merged/Rejected → serverversie lokaal overnemen, uit wachtrij
           RetryLater → RegisterFailure (5 s … 5 min terugval)
  3. PULL  sinds SyncCursor.LastServerSequence → PullResponse (herhalen zolang HasMore)
  4. bijlagen uploaden als er wifi is of als de gebruiker dat forceert
```

GPS-punten zijn **idempotent**: de sleutel is `(TrackId, Sequence)`. Dubbel versturen na een verbroken verbinding is dus geen probleem.

## Kansrekening (`Probability`)

- **POA** per sector wordt vastgesteld door de zoekleider (som = 1).
- **POD** per opdracht: uit de debriefing, of berekend uit de tracks met coverage `C = W·L/A` en `POD = 1 − e^(−C)`.
- **Cumulatieve POD** per sector: `1 − Π(1 − PODᵢ)`.
- **Resterende kans** `POA × (1 − cumPOD)` bepaalt waar het volgende team heen gaat.
- Na zoeken zonder resultaat worden de POA's opnieuw verdeeld (Bayes) met `UpdatedPoas`.

## Bekende beperkingen en volgende stappen

- Conflicten op niet-statusvelden worden opgelost als **het hele record wint** (nieuwste versie), aangevuld met lege velden van de andere kant. Als blijkt dat zoekleider en teamleider vaak tegelijk dezelfde velden wijzigen, gaan we over op samenvoegen per veld.
- `Segment.Boundary` is een lijst WGS84-punten. Op de server wordt die een PostGIS-`geometry(Polygon, 4326)`, in SQLite JSON.
- Het profiel van de vermiste (`LostPersonCategory`) bepaalt later de kansringen. De afstanden per categorie leggen we vast in een aparte, aanpasbare tabel.
