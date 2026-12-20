# SPOOR-server

Eén programma (Docker-container) voor:

- **Sync voor de app:** zoekers melden zich aan met een 6-cijferige code; tracks, opdrachten, waarnemingen en foto's gaan heen en weer.
- **Webdashboard voor de commandopost:** op het serveradres in de browser (wachtwoord = `SPOOR_ADMIN_PASSWORD`).

## Instellingen (omgevingsvariabelen)

| Variabele | Betekenis | Standaard |
|---|---|---|
| `SPOOR_ADMIN_PASSWORD` | Wachtwoord voor het dashboard | willekeurig, staat in de log en in `/data/admin-password.txt` |
| `SPOOR_DATA` | Map voor database en foto's | `/data` in Docker |
| `SPOOR_STORE` | `sqlite` of `memory` (alleen voor testen) | `sqlite` |
| `SPOOR_PUBLIC_URL` | Vast adres voor telefoons (voor de QR-code), bijv. `https://spoor.sosdroneteam.nl` | automatisch |
| `SPOOR_CLOUDFLARED_METRICS` | Testopstelling: metrics-adres van cloudflared om het tunneladres op te vragen | — |
| `SPOOR_OPENAIP_KEY` | API-sleutel van openaip.net (of zet hem in `/data/openaip-key.txt`) | — |
| `SPOOR_DRONE_WMS` | Optioneel: WMS met dronezones (de PDOK-dienst `drone-no-flyzones` bestaat niet meer) | uit |

**Officiële dronezones:** het zoneringsbestand van IenW (ED-318-formaat, `ED318zoneringsbestand_….json`) staat in `/data/geozones-ed318.json`. Een nieuwe versie zet je erop via het dashboard (kaartje *Dronezones (officieel)* → *Zoneringsbestand bijwerken*). Dashboard en app tonen de zones met het bericht van de overheid, hoogtes en tijden; de app bewaart ze ook offline.

**Luchtruim:** de server haalt het Nederlandse luchtruim één keer per dag bij openAIP op (licentie CC BY-NC 4.0, bronvermelding verplicht), houdt de zones die voor drones ertoe doen (CTR, ATZ, verboden/beperkt/gevaarlijk gebied en laag beginnend luchtruim) en geeft ze via `/api/airspaces` aan dashboard en app. Natuurgebieden en tijdelijke beperkingen (NOTAM) zitten er niet in: GoDrone blijft leidend.

Alles staat in de map `/data`: `spoor.db` (SQLite) en `attachments/`. **Maak daar dagelijks een back-up van.**

## Hosten

De server moet via **HTTPS** bereikbaar zijn (de app weigert gewoon HTTP op straat).

### Optie A: eigen VPS met Docker (goedkoop, ca. € 5 per maand)
1. VPS met Ubuntu en Docker (bijv. Hetzner, TransIP of DigitalOcean).
2. DNS-record van bijv. `spoor.sosdroneteam.nl` naar het IP-adres van de VPS.
3. Kopieer `deploy/docker-compose.yml` naar de VPS, maak er een `.env` naast (zie het bestand) en start met `docker compose up -d`. Caddy regelt het HTTPS-certificaat vanzelf.

### Optie B: Azure App Service (Web App for Containers)
1. Maak een Web App (Linux, container) met image `ghcr.io/eefvandestay-hash/sos-sarapp/spoor-server:latest`.
2. App-instellingen: `SPOOR_ADMIN_PASSWORD`, `SPOOR_DATA=/home/data`, `WEBSITES_PORT=8080`, `WEBSITES_ENABLE_APP_SERVICE_STORAGE=true`.
3. HTTPS en een `*.azurewebsites.net`-adres krijg je automatisch.

Het image staat in GitHub Packages. Dat pakket is standaard **privé**: maak het openbaar (Packages → spoor-server → Package settings → Change visibility), of geef de host een GitHub-token om in te loggen.

## Eerste gebruik
1. Open het serveradres in de browser en log in.
2. Maak een zoekactie aan (vink *oefendata* aan om te testen).
3. Zoekers openen de app, vullen het serveradres, de aanmeldcode en hun naam in, en tikken op **Aanmelden**.

## Lokaal testen
```bash
dotnet run --project src/Spoor.Server            # http://localhost:5000, wachtwoord staat in de console
dotnet build tests/Spoor.Server.Tests && dotnet tests/Spoor.Server.Tests/bin/Debug/net10.0/Spoor.Server.Tests.dll src/Spoor.Server/bin/Debug/net10.0/Spoor.Server.dll
```

## Kleurscan: te controleren punten

Kleurtreffers worden te controleren punten (K-001 …) en gaan automatisch naar het team van de sector of naar het dichtstbijzijnde team. Zie `integrations/kleurscan/LEESMIJ.md`.

| Methode | Pad | Wie |
|---|---|---|
| POST | `/api/operations/{id}/checkpoints` | admin: JSON-lijst met treffers (Kleurscan rechtstreeks) |
| POST | `/api/operations/{id}/checkpoints/import?name=…` | admin: GPX/KML/CSV/JSON-bestand als body (dashboard) |
| GET | `/api/operations/{id}/checkpoints` | admin: alle punten met status |
