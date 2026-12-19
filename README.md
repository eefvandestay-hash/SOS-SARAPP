# SPOOR

Veldapp voor SAR-zoekacties: zoekwerk borgen (tracks, dekking, POD, waarnemingen) en zoekgebieden uitwerken. Offline eerst, synchroniseren zodra er bereik is.

## Structuur

```
src/Spoor.Core/            gedeeld datamodel (.NET 8, geen afhankelijkheden)
  Common/  Domain/  Geo/  Sync/
  Tracking/                GPS-filter (nauwkeurigheid, sprongen, hartslagpunt bij stilstand)
src/Spoor.App/             .NET MAUI-app (net10.0-android, net10.0-ios)
  Data/                    SQLite: documentopslag + sync-wachtrij + GPS-punten
  Services/                TrackRecorder, sessie, demodata
  ViewModels/ Views/       Mijn opdrachten, Opdracht (start/hervat/afronden)
  Platforms/Android/       foreground service voor GPS met scherm uit
  Platforms/iOS/           achtergrondlocatie (CLLocationManager)
tests/Spoor.Core.Checks/   zelfstandige controles (dotnet run)
docs/DATAMODEL.md          model, sync-principes en kansrekening
```

## Eerste keer draaien (Android, Windows)

Vereist: .NET 10 SDK met MAUI-workload (`dotnet workload install maui-android`) en een Android-emulator of telefoon met USB-foutopsporing.

```bash
dotnet build src/Spoor.App -f net10.0-android
dotnet build src/Spoor.App -f net10.0-android -t:Run      # start op emulator/telefoon
dotnet run --project tests/Spoor.Core.Checks              # controles van het model
```

Of in Visual Studio: `Spoor.App` als opstartproject, doel *Android Emulator* of je telefoon, F5.

De app vult zichzelf bij de eerste start met de oefenactie **2026-DEMO Hoog Soeren** (Team Bravo, opdrachten OPD-01 en OPD-02).

### Tracking testen zonder naar buiten te gaan
- **Emulator:** *Extended controls (…) → Location → Routes*: laad een GPX of klik een route en druk op *Play route*.
- **Telefoon:** gewoon een rondje lopen. Zet het scherm uit; de melding "SPOOR – zoekactie" blijft staan en de track loopt door.

### Bekend aandachtspunt Android
Sommige merken (Samsung, Xiaomi, Huawei) stoppen apps op de achtergrond ondanks de foreground service. Zet SPOOR bij *Batterij* op **Onbeperkt** of *Niet optimaliseren*. Een knop daarvoor in de app komt later.

## iOS
Bouwen vanaf Windows kan alleen met een gekoppelde Mac (Visual Studio → *Pair to Mac*) en een Apple Developer-account. De code en Info.plist (achtergrondlocatie) staan al klaar.
