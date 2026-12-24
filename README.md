# Mii BMS Reader

Android-App (C#, .NET 10 für Android) zum Auslesen des HV-Batteriemanagements
eines **Seat Mii electric** (baugleich VW e-up! / Skoda Citigo e iV, ab 2020)
über einen **OBDLink LX** (Bluetooth Classic / SPP) oder einen **Bluetooth-LE-Adapter**
wie den **Veepeak OBDCheck BLE+**.

## Was die App liest

| Bereich | Werte |
|---|---|
| Übersicht (Live, ca. alle 1,5 s) | SoC wie im Kombiinstrument (Lademanagement 0x765/0x7CF, DID 0x1DD0), SoC absolut, Packspannung, Strom, Leistung, Temperatur, Zell-Min/Max/Delta |
| Fahrzeug | VIN (Motorelektronik 0x7E0/0x7E8, DID 0xF802, Rückfall 0xF190) |
| Zellen | alle 84 Zellspannungen (14 Module × 6), Balkendiagramm. Live: je Durchlauf jede 4. Zelle (rotierend), Temperaturen nach jeder Runde |
| Temperaturen | bis zu 16 Temperatursensoren |
| Kapazität | Kapazität in Ah, SoH gesamt und je Zelle, Lebenszeit-Zähler kWh |

Adressen und Umrechnungen stammen aus dem OVMS-Projekt
(`vehicle_vweup/src/vweup_obd.h` + `.cpp`, MIT-Lizenz).

## Fahrten aufzeichnen (Reiter „Fahrten“)

- Start/Stopp per Knopf; läuft als Vordergrund-Dienst mit Benachrichtigung weiter, auch bei gesperrtem Bildschirm.
- Intervall 5 s / 10 s / 30 s / 1 min. Pro Messpunkt: Akku (SoC, Spannung, Strom, Leistung, Temperatur, Zell-Min/Max/Δ),
  Antrieb (Geschwindigkeit, Motorleistung, Beschleunigung, Gang, Außentemperatur, km-Stand, Fahrpedal falls unterstützt) und GPS.
- Alle 84 Zellen + Temperatursensoren höchstens einmal pro Minute; dazwischen wird der letzte Wert wiederholt.
- Name = Startzeit (umbenennbar). Metadaten: Dauer, Distanz (GPS), SoC Start/Ende, Höchstgeschwindigkeit, Energie, Verbrauch,
  Start- und Zielort (Android-Geocoder). Unter 3 Messpunkten fragt die App beim Beenden, ob behalten oder gelöscht werden soll.
- Start nur mit Fahrzeugverbindung; GNSS-Signalqualität wird im Reiter angezeigt.
- Ansicht als Diagramm (2 Parameter, X-Achse Zeit oder Distanz) oder als Track auf OpenStreetMap (Mapsui),
  eingefärbt nach Geschwindigkeit: weiß → grün → gelb → rot. Über „Färbung nach“ auch nach Verbrauch,
  Batterie-/Motorleistung, Strom, Beschleunigung, Fahrpedal, SoC, Spannung, Zellwerten, Temperaturen oder Höhe
  (nur was in der Fahrt genug Abstufungen hat). Skala: 2.–98. Perzentil, negative Werte (Rekuperation) blau.
- Karte als PNG teilen oder speichern („Bild teilen“ / „Bild speichern“), wahlweise mit Fahrtdaten
  (Name, Datum, Strecke, Dauer, Verbrauch, SoC, Start/Ziel) und Farblegende als Overlay.
  Die OSM-Quellenangabe ist immer im Bild.
- Fahrt als Video (MP4, „Video erstellen“ unter der Karte): fester Kartenausschnitt mit wachsendem Trail in der
  gewählten Färbung. Einstellbar: Länge (5–300 s), Seitenverhältnis (16:9, 9:16, 1:1, 4:5, 4:3), Auflösung, bis zu
  6 Werte (SoC, Geschwindigkeit, Strecke, Uhrzeit …) und ihre Ecke. Zwischen den Messpunkten wird interpoliert.
  Braucht Internet für die Kartenkacheln; unterstützt das Gerät die Auflösung nicht, wird eine kleinere benutzt.
- Export als CSV (Semikolon, Dezimalkomma – passt für deutsches Excel) über Teilen oder „Speichern unter“.
- Gespeichert wird im App-Ordner: `recordings/<Startzeit>/meta.json` + `data.csv`.

## Ladekurve (Reiter „Ladekurve“)

- Ladevorgänge werden **automatisch erkannt**: Akku-Strom mindestens 30 s unter −5 A, das Auto steht
  (Geschwindigkeit 0 oder Motorsteuergerät schläft). Der Gangwahlhebel wird nicht genutzt – das
  Motorsteuergerät antwortet beim Laden meist nicht und kennt kein „P“.
- **Ende**: 2 Minuten lang kein Ladestrom (über −1 A) oder Verbindung weg. Punkte nach dem letzten
  Ladestrom werden verworfen; kurze Pausen der Säule unterbrechen den Vorgang nicht.
- Aufzeichnung alle 10 s: SoC, Spannung, Strom, Leistung, Akku-Temperatur, Zell-Min/Max.
  Ohne Ladung wird nur der Strom gelesen (eine Anfrage alle 10 s).
- **AC/DC** automatisch: über 7,5 kW (mehr als das Bordladegerät) = DC.
- Anzeige: Ladeleistung (kW) und SoC (%) über Minuten, dazu Energie, Spitzen-/Mittelleistung, Dauer,
  SoC von–bis, Zeit 10 → 80 % (wenn möglich), Temperatur, höchste Zellspannung. CSV-Export, Löschen.
- **App offen und verbunden**: immer aktiv. **App geschlossen**: Einstellung „Ladevorgänge im Hintergrund
  aufzeichnen“ – der minütliche Hintergrunddienst erkennt Ladestrom, behält dann die Verbindung und
  zeichnet bis zum Ende auf (Adapter muss stecken). Bei Ladebeginn und -ende wird zusätzlich ein
  SOH-Datenpunkt erfasst (falls die SOH-Erfassung an ist).
- Gespeichert unter `files/charges/` im gleichen Format wie Fahrten.

## Beschleunigungstest (Reiter „0–100“)

- *Messung bereit machen*: Die App liest dann nur noch Geschwindigkeit (`F40D`) und Motorleistung (`147E`)
  aus der Motorelektronik, ohne Steuergerätewechsel, so schnell der Adapter kann. Die Messrate wird angezeigt.
- Automatische Starterkennung: Stillstand (0 km/h, Phase < 5 km/h), danach steigt die Geschwindigkeit → Lauf.
  Der Losfahrzeitpunkt wird aus den ersten Messpunkten auf 0 km/h zurückgerechnet. Die Zeiten für 30/50/100 km/h
  sind zwischen zwei Messpunkten linear interpoliert.
- Läuft gleichzeitig eine Fahrtaufzeichnung, liest diese während der Bereitschaft keine Zellen, und während
  eines Laufs übernimmt sie Geschwindigkeit und Leistung aus der Messschleife. Die SOH-Prüfung pausiert.
- Ende: Geschwindigkeit sinkt um 3 km/h oder steigt 2 s lang nicht mehr. Gespeichert wird nur, wenn 30 km/h
  in höchstens 5 s erreicht wurden. Normales Anfahren erzeugt also keine Läufe.
- Diagramm: X = Zeit, Y = Geschwindigkeit (links) und Motorleistung (rechts), mit Markierungen.
  Darunter die Liste aller Läufe mit Bestzeiten (★). Daten: `files/sprints/<Startzeit>.json`.

## SOH-Schätzung (Reiter „SOH“, experimentell)

- Ein/Aus unter Einstellungen → „Autonome SOH-Datenerfassung“. Ist sie aus, zeigt die SOH-Seite einen Hinweis.
- **Prüfintervall „Jede Minute“:** ein Vordergrunddienst (Typ *connectedDevice*, dauerhafte, unauffällige
  Benachrichtigung) wird per Wecker (`setExactAndAllowWhileIdle`) jede Minute geweckt. Periodische Jobs
  erlaubt Android nur alle 15 Minuten. Diese Variante gibt es als sparsamere Einstellung „Alle 15 Minuten“.
- Jede Prüfung: Adapter verbinden → `ATRV`. Liegt die Bordspannung unter **13,0 V**, schläft das Auto
  und es gehen **keine** CAN-Anfragen raus. Sonst werden SoC, Ah/kWh-Zähler, km-Stand, Temperaturen
  und der BMS-SOH gelesen, danach wird sofort getrennt. Ist die App verbunden, wird deren Verbindung genutzt.
- Gespeichert werden der Startpunkt beim Aufwachen, alle 15 Minuten ein Zwischenpunkt, der letzte Punkt
  vor dem Einschlafen sowie je ein Punkt beim manuellen Verbinden und Trennen.
- Berechnung (`Core/Soh.cs`): Für Abschnitte mit mindestens *x* % SoC-Hub (einstellbar, Standard 10 %)
  gilt Kapazität = netto entnommene Ah / ΔSoC und SOH = Kapazität / 120 Ah. Punkte mit mehr als 30 A
  (unter Last) bilden keine Abschnittsgrenzen. Gemittelt wird mit Gewicht ΔSoC². Der Fehlerbereich ist die
  gewichtete Streuung, mindestens aber die Messauflösung bzw. ±1 %p (bei nur einem Abschnitt ±3 %p).
- Daten: `files/soh/points.json`. Zurücksetzen auf der SOH-Seite.

## Anonymer SOH-Vergleich (im Reiter „SOH“, freiwillig)

- Beim ersten Start fragt die App: **Ja, teilen** / **Nein** / **Später erinnern** (nach 7 Tagen erneut).
  Im Dialog steht ein Link zum Datenschutzhinweis (`Assets/datenschutz.txt`).
- Ein/Aus jederzeit unter Einstellungen → „Anonymer SOH-Vergleich“. Dort auch **„Meine Daten löschen“**
  (löscht den Eintrag auf dem Server und vergisst die Kennung).
- Gesendet werden nur: geschätzter SOH (0,5-%-Schritte) mit Fehlerbereich, BMS-SOH, km-Stand auf 1000 gerundet,
  Akku-Variante und das Adaptermodell (Bluetooth-Name auf eine feste Liste abgebildet, z. B. `obdlink-lx`, sonst `other`;
  dazu Classic/BLE). Kein VIN, kein Ort, kein Konto, keine MAC. Den Monat setzt der Server.
  Liste funktionierender Adapter: `GET https://api.upmiigo.de/v1/adapters`.
- Akku-Variante: `36.8kWh` (ab Modelljahr 2020) oder `18.7kWh` (e-up! 2013–2019). Die App erkennt sie an der vom BMS
  gemeldeten Kapazität (unter 75 Ah = 18,7 kWh), sonst am FIN-Modelljahr (bis 2019 = 18,7 kWh); in den Einstellungen
  auch von Hand wählbar (`Core/Battery.cs`, `Platform/BatterySetting.cs`). Verglichen wird nur innerhalb einer Variante.
- Fahrzeugjahr (freiwillig, abschaltbar): Erstzulassung aus den Einstellungen, sonst das Modelljahr aus der 10. FIN-Stelle
  (`VinYear` in `Core/SohShare.cs`). Auf dem Handy wird nur das Jahr gespeichert, gesendet wird nur das Jahr.
  Die Punktwolke lässt sich nach Fahrzeugjahr einfärben.
- Kennung (16 Byte) und Geheimnis (32 Byte) entstehen zufällig auf dem Handy. Nur mit dem Geheimnis lässt sich
  der Eintrag ändern oder löschen. Gesendet wird nur bei geöffneter App (App-Start, Reiter „SOH“),
  höchstens einmal am Tag und nur bei geändertem Wert, sonst einmal pro Woche (`SohShare.NeedsUpload`).
  Der Eintrag wird überschrieben, es entsteht kein Verlauf. Diese Info steht auch in der Zustimmung und in den Einstellungen.
- Im Reiter „SOH“ steht direkt unter „Geschätzter SOH“ eine Punktwolke SOH über km (antippen = Vollbild, dort Punkt antippen = Werte). Wer teilt, sieht alle Fahrzeuge, das eigene orange
  hervorgehoben. Wer nicht teilt, sieht nur den eigenen Punkt und es wird nichts abgerufen.
  Gegen senkrechte Streifen durch die 1.000-km-Rundung bekommt jeder Punkt einen festen Versatz (−500 … +499 km),
  abgeleitet aus seiner Kennung (`SohShare.JitterKm`, gleich im Server). Er springt nicht und lässt sich nicht herausmitteln.
- Server: Node.js + MySQL im Ordner `server/` (systemd-Dienst hinter Apache) mit Einrichtungsanleitung (`server/README.md`).
  Adresse fest im Code: `https://api.upmiigo.de` (`Core/SohShare.cs` → `ServerUrl`).

## Einstellungen und eigener Infotext

Reiter „Einstellungen“: Bildschirm anlassen, CSV-Format, Versionshinweise (App, Android, .NET, Mapsui, SkiaSharp, OSM-Lizenz).
Der Text unter „Über diese App“ steht in **`src/MiiBmsReader/Assets/info.txt`** und kann frei geändert werden.

## Sprachen

Die App gibt es auf Deutsch und Englisch. Standard ist die Sprache des Handys (Deutsch, sonst Englisch).
Umstellen lässt sie sich unter Einstellungen → „Darstellung“ → „Sprache“ und ab Android 13 auch in den
Android-Einstellungen → Apps → UpMiiGo → Sprache. Zahlen und Datum folgen der Sprache (15,2 bzw. 15.2).

- Im Code steht der deutsche Text, eingepackt in `T("…")` bzw. `Tf("… {0} …", wert)` (`Core/Loc.cs`).
- Übersetzungen liegen in `src/MiiBmsReader/Assets/i18n/<sprache>.json`: links der deutsche Text, rechts die Übersetzung.
  Fehlt ein Eintrag, erscheint der deutsche Text.
- Neue Sprache: Datei `en.json` kopieren (z. B. `fr.json`), rechte Seite übersetzen, die Sprache in
  `Resources/xml/locales_config.xml` und in `Platform/AppLanguage.cs` (`Supported`) eintragen.
- Datenschutzhinweis und Infotext: `Assets/datenschutz.<sprache>.txt` bzw. `info.<sprache>.txt`
  (fehlt die Datei, wird die deutsche genommen). Die Webseite gibt es als `server/public/datenschutz-en.html`.
- Die Tests (`tests/CoreTests`) prüfen, dass jede Übersetzungsdatei gültig ist und alle Platzhalter enthält.

## Einrichtung

1. **Visual Studio 2026** → Installer → Workload **„.NET Multi-platform App UI development“**
   (bringt .NET for Android, Android SDK und JDK mit).
2. `MiiBmsReader.sln` öffnen, Startprojekt **MiiBmsReader** wählen.
3. Am Handy **Entwickleroptionen + USB-Debugging** aktivieren, per USB verbinden,
   oben im Debug-Ziel das Handy auswählen, F5.
4. **OBDLink LX koppeln**: Adapter einstecken, Zündung an, Pair-Taste am Adapter drücken,
   in den Android-Bluetooth-Einstellungen koppeln.
   **Veepeak OBDCheck BLE+ und andere BLE-Adapter** werden *nicht* gekoppelt: einfach einstecken,
   in der App *Verbinden* tippen, die App sucht 5 s danach (Berechtigung „Geräte in der Nähe“ erlauben).
5. App starten → *Verbinden* → *Alles lesen* bzw. *Live ▶*.

Das Auto muss wach sein (Zündung an / „Ready“ oder laden), sonst kommt `NO DATA`.

## Adapter (Einstellungen → „OBD-Adapter“)

- **Automatisch** (Standard): erst der zuletzt verbundene Adapter, sonst gekoppelte Classic-Adapter
  plus 5 s BLE-Suche. Ist genau ein OBD-artiger Adapter da, wird er genommen, sonst erscheint eine Auswahl.
- **Bluetooth Classic** bzw. **Bluetooth LE** schränkt die Suche ein.
- BLE-Profile: `FFF0/FFF1/FFF2` (Veepeak), `FFE0/FFE1` (HM-10), `18F0/2AF0/2AF1` (vLinker),
  `E7810A71…` (iOS-Vlink). Unbekannte Profile: erster Dienst mit Notify- und Write-Charakteristik.
- Günstige ELM327-Klone kennen oft kein `AT FC SH`. Die App erkennt das und liest trotzdem weiter.
  Kurze Antworten (≤ 7 Byte, z. B. Anzeige-SoC vom Lademanagement) gehen weiterhin, nur lange
  Antworten von Steuergeräten mit ungewöhnlichem Adresspaar fehlen dann. Hinweis im Log.
- Hintergrund-SOH und Aufzeichnung nutzen den gespeicherten Adapter, egal ob Classic oder BLE.

## Android Auto

Die App erscheint in Android Auto als **„UpMiiGo“** (Car App Library, Kategorie *IOT*). Android Auto
erlaubt nur feste Vorlagen. Deshalb gibt es dort eine Liste mit Ladestand, Leistung, Zellen, Akkutemperatur,
SOH-Schätzung und Status, dazu oben „Verbinden“/„Trennen“. Ist der Adapter verbunden, werden die Werte
alle 2 s aktualisiert. Diagramme und Karte gehen im Auto nicht.

Weil die App nicht aus dem Play Store kommt, muss man das in Android Auto einmal freischalten:
Android-Auto-Einstellungen → ganz unten 10× auf „Version“ tippen → Entwicklermodus →
Menü ⋮ → *Entwicklereinstellungen* → **„Unbekannte Quellen“** aktivieren. Danach Handy neu mit dem Auto verbinden.
Zum Testen ohne Auto: *Desktop Head Unit* (DHU) aus dem Android SDK.

Das Verbinden im Auto nutzt den zuletzt am Handy verbundenen Adapter. Einmal muss also am Handy verbunden werden.

## Projektaufbau

```
src/MiiBmsReader/
  Core/                    plattformunabhängig, testbar
    IObdTransport.cs       Schnittstelle + Exceptions
    StreamTransport.cs     liest bis zum ELM-Prompt '>' (Hintergrund-Thread, Timeouts)
    Elm327Client.cs        AT-Initialisierung, UDS 0x22, Sicherheitsfilter
    IsoTpParser.cs         setzt Einzel-/Mehrfach-CAN-Frames zusammen
    MiiBms.cs              DIDs, Umrechnungen, Snapshot, BmsReader
    Drive.cs               Antriebswerte (Motorelektronik, km-Stand)
    Recording.cs           Kanäle, Speicherung, Statistik, CSV-Export, Farbskala
    Recorder.cs            Aufzeichnungsschleife
    Soh.cs                 SOH-Datenpunkte, Berechnung, Speicher, Sampler
    Sprint.cs              Beschleunigungstest: Messschleife, Starterkennung, Auswertung, Speicher
    SohShare.cs            anonymer SOH-Vergleich: Rundung, Plausibilität, JSON
    TripVideo.cs           Fahrt-Video: Einstellungen, Zeitraffer, Interpolation, Kartenausschnitt
  Platform/
    BluetoothSppTransport.cs   RFCOMM-Verbindung zum OBDLink LX
    BleObdTransport.cs         Bluetooth-LE-Verbindung (GATT) z. B. Veepeak OBDCheck BLE+
    AdapterConnector.cs        Adapter finden (gespeichert / gekoppelt / BLE-Scan) und verbinden
    CarApp.cs                  Android-Auto-Oberfläche (Car App Library)
    SprintChartView.cs         Diagramm eines Beschleunigungslaufs
    CellBarView.cs             Balkendiagramm der Zellspannungen (Min/Max markiert, antippbar)
    LineChartView.cs           Liniendiagramm für Aufzeichnungen
    TrackMapView.cs            Karte mit farbigem Track (Mapsui / OpenStreetMap)
    TripVideoExporter.cs       Fahrt-Video: Ablauf und Kartenkacheln
    TripVideoRenderer.cs       Fahrt-Video: Einzelbilder (SkiaSharp)
    TripVideoEncoder.cs        Fahrt-Video: H.264/MP4 (MediaCodec, OpenGL ES)
    RecordingService.cs        Vordergrund-Dienst für die Aufzeichnung
    SohJobService.cs           SOH-Hintergrundprüfung: minütlicher Dienst, 15-min-Job, Neustart-Empfänger
    AndroidLocationSource.cs   GPS
    CsvShareProvider.cs        stellt CSV-Exporte zum Teilen bereit
    AppSession.cs              gemeinsamer Zustand von Activity und Dienst
    TileView.cs                Kachel für einen Messwert
    UiTheme.cs                 Farben und Stile (hell, blaue Akzente)
  MainActivity*.cs         Oberfläche (ohne XML-Layouts, alles im Code), je Seite eine Datei
tests/CoreTests/           Konsolen-Tests mit simuliertem ELM327 (kein Auto nötig)
```

Tests ausführen: `dotnet run --project tests/CoreTests`

## Sicherheit

Die App sendet ausschließlich **lesende** Anfragen (UDS-Service `0x22`).
Das manuelle Eingabefeld lässt nur AT-Befehle und `22xxxx` zu – Schreib-, Routine-
und Sitzungs-Services (`2E`, `31`, `10`, `14` …) sind gesperrt.

## Bekannte Grenzen / offene Punkte

- **Nicht am Fahrzeug getestet.** Die Protokoll-Logik ist mit einem Simulator getestet,
  die Android-Oberfläche wurde nicht kompiliert (kein Android-SDK in der Erstellungsumgebung).
- Zellspannungen werden einzeln abgefragt (84 Anfragen) und sind daher **nicht zeitgleich**
  gemessen. Für Vergleiche besser im Stand oder beim Laden lesen.
- Die Zuordnung Temperatursensor → Modul ist nicht dokumentiert; Sensoren werden nur durchnummeriert.
- Modultemperaturen werden vorzeichenbehaftet gelesen (OVMS liest unsigned) – bei Minusgraden prüfen.
- Gen1-Fahrzeuge (e-up! bis 2019, 102 Zellen) brauchen andere Konstanten in `MiiBmsDids`.

## Ideen für später

CSV-Export / Logging während der Ladung, Diagramm über Zeit, Benachrichtigung bei
großer Zellabweichung, Lademanagement-Steuergerät (0x765/0x7CF) für Ladeleistung und BMS-Modus.

## Lizenz

Copyright (C) 2026 Anselm L.

UpMiiGo ist freie Software: Du kannst sie unter den Bedingungen der GNU General Public License,
Version 3 oder (nach deiner Wahl) jeder späteren Version, weitergeben und/oder verändern (SPDX: `GPL-3.0-or-later`).
Den vollständigen Text findest du in [`LICENSE`](LICENSE). Die Adressen und Umrechnungen aus dem OVMS-Projekt
stehen unter der MIT-Lizenz.
