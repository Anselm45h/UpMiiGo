# UpMiiGo – Ablaufdiagramme

Stand: 24.11.2026 (Code inkl. neuem Reconnect mit Countdown). Quelle der Diagramme ist Mermaid; GitHub und VS Code (mit Mermaid-Erweiterung) zeigen die Blöcke direkt an. Gerenderte Bilder liegen in `docs/flowchart/` als SVG und PNG.

## Inhalt

- [1. Gesamtübersicht: App-Start, Reiter, Schließen, Android Auto](#1.-gesamtübersicht:-app-start,-reiter,-schließen,-android-auto)
- [2. Verbindungsaufbau (BLE/SPP, ELM327)](#2.-verbindungsaufbau-(ble/spp,-elm327))
- [3. Verbindungsabriss und automatisches Neuverbinden](#3.-verbindungsabriss-und-automatisches-neuverbinden)
- [4. Hintergrunddienste: SohMonitorService, SohJobService, RecordingService](#4.-hintergrunddienste:-sohmonitorservice,-sohjobservice,-recordingservice)
- [5. SOH-Schätzung und anonymer Vergleich](#5.-soh-schätzung-und-anonymer-vergleich)

**Legende:** Abgerundet = Start/Ende · Raute = Entscheidung · Doppelrahmen = Android-Dienst · Zylinder = Daten/Server · gestrichelt = indirekte Verbindung

## 1. Gesamtübersicht: App-Start, Reiter, Schließen, Android Auto

Was beim Start passiert, welche Reiter es gibt, was beim Schließen mit der Verbindung geschieht und wie Android Auto angebunden ist. Activity, Dienste und Android Auto teilen sich den Zustand über `AppSession`.

![1. Gesamtübersicht: App-Start, Reiter, Schließen, Android Auto](flowchart/1-uebersicht.svg)

<details><summary>Mermaid-Quelltext</summary>

```mermaid
flowchart TD
    START(["App-Start<br/>MainActivity.OnCreate"]) --> INIT["Theme + Sprache anwenden<br/>Einstellungen laden<br/>SohCapture.Apply: Hintergrunddienst/Job passend starten"]
    INIT --> ADOPT{"Läuft schon eine<br/>Hintergrundverbindung?<br/>(z. B. Ladelog)"}
    ADOPT -- ja --> TAKE["App übernimmt Verbindung<br/>AdoptBackgroundConnection"]
    ADOPT -- nein --> UI
    TAKE --> UI["Oberfläche im Code aufbauen<br/>App-Leiste · Verbindungsleiste · Reiter"]
    UI --> ASK{"Erster Start bzw.<br/>„Später erinnern“ fällig?"}
    ASK -- ja --> DLG["Dialog: SOH anonym vergleichen?<br/>Ja, teilen / Nein / Später erinnern"]
    ASK -- nein --> MAIN
    DLG --> MAIN

    MAIN(["Hauptansicht"]) --> CONN["Knopf „Verbinden“<br/>→ siehe Diagramm 2"]
    MAIN --> TABS{"Reiter"}
    TABS --> T1["Übersicht<br/>Alles lesen · Live ▶ · Zellen auslesen<br/>SoC, Leistung, Spannung, Strom,<br/>Zellen-Balken, Temperaturen, Kapazität, Fun Facts"]
    TABS --> T2["Fahrten<br/>Aufzeichnung Start/Stopp, GNSS-Anzeige,<br/>Liste → Detail: Diagramm / Karte,<br/>Bild teilen, CSV, Umbenennen, Löschen"]
    TABS --> T3["Ladekurve<br/>Automatische Ladeerkennung, AC/DC,<br/>Leistung + SoC über Zeit, CSV, Löschen"]
    TABS --> T4["0–100<br/>Messung bereit machen → Starterkennung,<br/>Zeiten 30/50/100 km/h, Bestzeiten"]
    TABS --> T5["SOH<br/>Geschätzter SOH, Datenpunkte,<br/>Punktwolke + anonymer Vergleich"]
    TABS --> T6["Log (nur Expertenmodus)<br/>Verbindungsprotokoll, eigene Befehle<br/>(nur AT + 22xxxx erlaubt)"]
    TABS --> T7["Einstellungen<br/>Allgemein, Benachrichtigungen, Anonymer Vergleich,<br/>Darstellung/Sprache, OBD-Adapter, Akku-Variante,<br/>Über, Versionen"]

    T2 -. Start .-> RS[["RecordingService<br/>Vordergrunddienst"]]
    T5 -. Upload/Abruf .-> SRV[("api.upmiigo.de")]
    T7 -. Schalter .-> BG[["SohMonitorService / SohJobService"]]

    MAIN --> CLOSE{"App wird geschlossen<br/>(OnDestroy)"}
    CLOSE -- "Aufzeichnung läuft" --> KEEP1["Verbindung bleibt,<br/>RecordingService nutzt sie"]
    CLOSE -- "Ladevorgang läuft" --> KEEP2["HandOverToBackground:<br/>Hintergrund trennt nach Ladeende"]
    CLOSE -- sonst --> DISC["Neuverbinden abbrechen,<br/>Verbindung trennen"]

    AA(["Android Auto<br/>UpMiiGoCarAppService"]) --> AAS["SocCarScreen: großer SOC-Ring, Leistung, Temperatur<br/>Details → BatteryCarScreen: Liste mit Ladestand,<br/>Leistung, Zellen, Temperatur, SOH, Status<br/>Aktion Verbinden/Trennen (gespeicherter Adapter)<br/>Werte alle 2 s solange sichtbar"]
    AAS -. gemeinsamer Zustand .-> SESS[("AppSession")]
    MAIN -. gemeinsamer Zustand .-> SESS
```

</details>

## 2. Verbindungsaufbau (BLE/SPP, ELM327)

Ablauf beim Tippen auf „Verbinden“ (`MainActivity.ConnectAsync` → `AdapterConnector` → `Elm327Client.InitializeAsync` → `AppSession.SetConnection`).

![2. Verbindungsaufbau (BLE/SPP, ELM327)](flowchart/2-verbindung.svg)

<details><summary>Mermaid-Quelltext</summary>

```mermaid
flowchart TD
    B(["Tippen auf „Verbinden“"]) --> RC{"Läuft gerade<br/>automatisches Neuverbinden?"}
    RC -- ja --> RCX["Neuverbinden abbrechen,<br/>laufenden Versuch abwarten (max. 20 s)"]
    RCX --> OK0{"Versuch hat<br/>geklappt?"}
    OK0 -- ja --> DONE
    OK0 -- nein --> CON
    RC -- nein --> CON{"Schon verbunden?"}
    CON -- ja --> DIS["Trennen:<br/>Live/0–100 stoppen, Aufzeichnung beenden,<br/>SOH-Punkt „Trennen“, Verbindung schließen"]
    CON -- nein --> PERM{"Bluetooth-Berechtigungen<br/>(Connect, ggf. Scan)?"}
    PERM -- fehlen --> REQ["Berechtigung anfragen<br/>→ danach erneut verbinden"]
    PERM -- ok --> JOB{"Hintergrundprüfung (SOH)<br/>belegt den Adapter?"}
    JOB -- ja --> WAIT["bis 30 s warten"] --> JOB2{"noch belegt?"}
    JOB2 -- ja --> BUSY["„Adapter ist noch belegt“"]
    JOB2 -- nein --> BT
    JOB -- nein --> BT{"Bluetooth an?"}
    BT -- nein --> BTOFF["„Bluetooth ist aus“"]
    BT -- ja --> STORED{"Gespeicherter Adapter<br/>(passend zur Adapterart)?"}
    STORED -- ja --> TRY1["Direkt verbinden"]
    TRY1 -- Erfolg --> INIT
    TRY1 -- Fehler --> SCAN
    STORED -- nein --> SCAN["Suchen:<br/>gekoppelte Classic-Geräte und/oder<br/>5 s BLE-Scan (je nach Adapterart)"]
    SCAN --> FOUND{"Treffer?"}
    FOUND -- keine --> NONE["Hinweis: koppeln bzw.<br/>Adapter/Zündung prüfen"]
    FOUND -- "genau 1 OBD-Adapter" --> TRANS
    FOUND -- mehrere --> PICK["Auswahl-Dialog"] --> TRANS

    TRANS{"Transport"} -- Classic --> SPP["BluetoothSppTransport<br/>RFCOMM / SPP (z. B. OBDLink LX)"]
    TRANS -- BLE --> BLE["BleObdTransport<br/>GATT: FFF0 / FFE0 / 18F0 / Vlink / generisch"]
    SPP --> INIT
    BLE --> INIT
    INIT["ELM327 initialisieren<br/>ATZ, ATE0, ATL0, ATS0, ATH1, ATCAF1, ATSP6, ATAT1<br/>(prüft AT FC SH-Unterstützung)"]
    INIT --> SET["AppSession.SetConnection<br/>Adapter merken"]
    SET --> START3["startet: Link-Überwachung (alle 2 s),<br/>Lade-Monitor, Fahrterkennung (alle 5 s)"]
    START3 --> RD["ATRV (12 V), Fahrzeugdaten/VIN,<br/>km-Stand, SOH-Punkt „Verbinden“"]
    RD --> DONE(["Verbunden"])
```

</details>

## 3. Verbindungsabriss und automatisches Neuverbinden

`AppSession.StartLinkWatch` prüft alle 2 s; bei Abriss läuft `StartReconnect` mit Countdown in der Statusleiste (`MainActivity.Status.cs`). Tippen auf die Leiste startet sofort einen Versuch (`ReconnectNow`).

![3. Verbindungsabriss und automatisches Neuverbinden](flowchart/3-neuverbinden.svg)

<details><summary>Mermaid-Quelltext</summary>

```mermaid
flowchart TD
    DONE(["Verbunden"]) --> WATCH{"Link-Überwachung:<br/>Verbindung tot?"}
    WATCH -- nein --> WATCH
    WATCH -- ja --> LOST["OnLinkLost: Verbindung freigeben,<br/>alten Socket im Hintergrund schließen<br/>(Fahrtaufzeichnung läuft mit GPS weiter)"]
    LOST --> OWN{"Verbindung gehörte<br/>dem Hintergrund?"}
    OWN -- ja --> BGSVC["Minütlicher Dienst übernimmt wieder"]
    OWN -- nein --> RL

    subgraph RECON["Automatisches Neuverbinden"]
        RL["Wartezeit berechnen:<br/>1. Versuch nach 3 s, dann alle 10 s,<br/>nach 5 min alle 30 s"]
        RL --> CD["Countdown in der Statusleiste<br/>„Versuch n in x s · Tippen = sofort“"]
        CD -- "Tippen" --> TRY
        CD -- "Zeit abgelaufen" --> SJ{"SOH-Job belegt<br/>den Adapter?"}
        SJ -- ja --> RL
        SJ -- nein --> TRY["Versuch mit gespeichertem Adapter<br/>Zeitlimit 25 s"]
        TRY -- Erfolg --> RE(["Wieder verbunden<br/>SetConnection + Log anhängen"])
        TRY -- Fehler --> VIS{"App sichtbar oder<br/>&lt; 30 min unsichtbar?"}
        VIS -- ja --> RL
        VIS -- nein --> GIVE["Aufgeben"]
    end
    GIVE -. "App wieder geöffnet (OnResume)" .-> RL
    RE --> DONE
```

</details>

## 4. Hintergrunddienste: SohMonitorService, SohJobService, RecordingService

`SohCapture.Apply` entscheidet zwischen minütlichem Vordergrunddienst und 15-Minuten-Job. Eine Prüfung kann die Verbindung für ein Ladelog oder eine automatische Fahrtaufzeichnung behalten.

![4. Hintergrunddienste: SohMonitorService, SohJobService, RecordingService](flowchart/4-hintergrund.svg)

<details><summary>Mermaid-Quelltext</summary>

```mermaid
flowchart TD
    SET(["Einstellungen /<br/>App-Start / Neustart des Handys<br/>(SohBootReceiver)"]) --> APPLY{"SohCapture.Apply:<br/>Was ist eingeschaltet?"}
    APPLY -- "Ladelog im Hintergrund oder<br/>Fahrten automatisch oder<br/>SOH „Jede Minute“" --> MON[["SohMonitorService<br/>Vordergrunddienst (connectedDevice)<br/>Wecker jede Minute"]]
    APPLY -- "nur SOH „Alle 15 Minuten“" --> JOB[["SohJobService<br/>JobScheduler, alle 15 min,<br/>ohne Benachrichtigung"]]
    APPLY -- "alles aus" --> OFF["Dienst und Job stoppen"]

    MON --> CHK
    JOB --> CHK
    subgraph CHECK["Eine Hintergrundprüfung (SohCapture)"]
        CHK{"0–100-Messung<br/>bereit?"} -- ja --> PAUSE["pausiert"]
        CHK -- nein --> APPCON{"App bereits<br/>verbunden?"}
        APPCON -- ja --> USE["bestehende Verbindung nutzen:<br/>SOH-Werte lesen"]
        APPCON -- nein --> FIND{"Bluetooth an +<br/>Adapter bekannt?"}
        FIND -- nein --> SKIP["überspringen"]
        FIND -- ja --> C20["Adapter verbinden (max. 20 s)<br/>ELM327 initialisieren"]
        C20 -- "nicht erreichbar" --> SLEEP
        C20 --> V12{"ATRV ≥ 13,0 V?"}
        V12 -- "nein: Auto schläft" --> SLEEP["Keine CAN-Anfragen<br/>ggf. Endpunkt speichern<br/>trennen"]
        V12 -- "ja: Auto wach" --> READ["SoC, Ah/kWh-Zähler, km,<br/>Temperaturen, BMS-SOH lesen<br/>Start-/Zwischenpunkt (alle 15 min) speichern"]
        READ --> CUR{"Ladestrom &lt; −5 A und<br/>Ladelog im Hintergrund an?"}
        CUR -- ja --> KEEPC["Verbindung behalten<br/>(background = true)<br/>→ Lade-Monitor zeichnet auf"]
        CUR -- nein --> DRV{"Fahrten automatisch an<br/>und ≥ 5 km/h?"}
        DRV -- ja --> KEEPD["Verbindung behalten<br/>→ Fahrterkennung startet Aufzeichnung"]
        DRV -- nein --> DISC["sofort trennen"]
    end

    KEEPC --> CM["ChargeMonitor: alle 10 s<br/>SoC, U, I, P, Temp, Zell-Min/Max"]
    CM --> CEND{"2 min kein Ladestrom<br/>oder Verbindung weg?"}
    CEND -- ja --> CSAVE["Ladevorgang speichern (files/charges)<br/>Hintergrundverbindung trennen"]

    KEEPD --> RS
    subgraph REC["RecordingService (Fahrtaufzeichnung)"]
        RS[["Vordergrunddienst<br/>Typ location (sonst connectedDevice)<br/>Benachrichtigung + WakeLock"]] --> GPS{"Standort erlaubt?"}
        GPS -- ja --> LOC["GPS + Fahrzeugdaten"]
        GPS -- nein --> NOLOC["nur Fahrzeugdaten"]
        LOC --> LOOP["Recorder: Messpunkt alle 5 s / 10 s / 30 s / 1 min<br/>Zellen höchstens 1× pro Minute"]
        NOLOC --> LOOP
        LOOP --> REND{"Ende?<br/>Stopp-Knopf, Trennen,<br/>Auto schläft / steht (Auto-Fahrt)"}
        REND -- ja --> RSAVE["meta.json + data.csv speichern<br/>Start-/Zielort nachschlagen<br/>&lt; 3 Punkte → behalten/löschen fragen"]
    end
    UI(["Reiter „Fahrten“: Start"]) --> RS
    TW(["Fahrterkennung bei verbundener App<br/>(alle 5 s Geschwindigkeit)"]) --> RS
```

</details>

## 5. SOH-Schätzung und anonymer Vergleich

Datenpunkte → Berechnung (`Core/Soh.cs`) → Anzeige; bei Einwilligung Upload und Abruf über `SohShareClient` (`https://api.upmiigo.de`).

![5. SOH-Schätzung und anonymer Vergleich](flowchart/5-soh.svg)

<details><summary>Mermaid-Quelltext</summary>

```mermaid
flowchart TD
    subgraph SRC["Datenpunkte (files/soh/points.json)"]
        P1["Verbinden / Trennen"]
        P2["Hintergrundprüfung<br/>Start · Zwischenpunkt · Ende"]
        P3["Ladebeginn / Ladeende"]
        P4["„Jetzt erfassen“ (Reiter SOH)"]
    end
    SRC --> CALC["SohCalculator: Abschnitte mit ≥ x % SoC-Hub<br/>Kapazität = Ah / ΔSoC, SOH = Kapazität / 120 Ah<br/>gewichtet mit ΔSoC², Fehlerbereich"]
    CALC --> VIEW["Reiter „SOH“: Geschätzter SOH,<br/>Abschnitte, Datenpunkte"]

    VIEW --> OPT{"Anonymer Vergleich<br/>eingewilligt?"}
    OPT -- nein --> OWN["Punktwolke nur mit eigenem Punkt<br/>nichts gesendet oder abgerufen"]
    OPT -- ja --> SYNC{"SyncAsync<br/>(App-Start/OnResume, Reiter SOH)<br/>Schätzung mit km vorhanden?"}
    SYNC -- nein --> WAITD["noch nichts senden"]
    SYNC -- ja --> NEED{"NeedsUpload:<br/>geändert (max. 1×/Tag)<br/>oder 1 Woche vergangen?"}
    NEED -- nein --> LOAD
    NEED -- ja --> POST["POST /v1/report<br/>SOH (0,5-%-Schritte), BMS-SOH, km auf 1000 gerundet,<br/>Akku-Variante, Adaptermodell, ggf. Jahr<br/>Kennung + Geheimnis (zufällig, lokal)"]
    POST --> LOAD["Vergleichsdaten laden"]
    LOAD --> SCAT["Punktwolke SOH über km<br/>alle Fahrzeuge, eigenes orange<br/>fester Versatz je Kennung (JitterKm)"]

    SETT(["Einstellungen"]) --> DEL["„Meine Daten löschen“<br/>POST /v1/delete, Kennung vergessen"]
    SETT --> TOG["Vergleich ein/aus,<br/>Fahrzeugjahr ein/aus, Akku-Variante"]
```

</details>

## Bilder neu erzeugen

```bash
npm i -g @mermaid-js/mermaid-cli
for f in docs/flowchart/*.mmd; do mmdc -i "$f" -o "${f%.mmd}.svg" -b white; mmdc -i "$f" -o "${f%.mmd}.png" -b white -s 2; done
```
