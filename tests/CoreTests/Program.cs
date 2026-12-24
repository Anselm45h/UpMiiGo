using System.Collections.Concurrent;
using System.Text;
using MiiBmsReader.Core;

// Einfache Testläufe ohne Framework: `dotnet run` im Ordner tests/CoreTests
int failed = 0;
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {name} {detail}");
    if (!ok) failed++;
}
bool Near(double? a, double b, double eps = 1e-6) => a is double x && Math.Abs(x - b) < eps;

// ---- ISO-TP-Parser
var single = IsoTpParser.Parse("7ED0462028CD2AAAA\r\r", 0x7ED);
Check("Single Frame", single.Count == 1 && Convert.ToHexString(single[0]) == "62028CD2");

var multi = IsoTpParser.Parse(
    "7ED100A6274CB2EE0\r7ED21000102030405\r", 0x7ED);
Check("Multi Frame", multi.Count == 1 && Convert.ToHexString(multi[0]) == "6274CB2EE00001020304",
      Convert.ToHexString(multi.FirstOrDefault() ?? []));

var foreign = IsoTpParser.Parse("7E80441000000\r7ED03620001\r", 0x7ED);
Check("Fremde CAN-ID ignoriert", foreign.Count == 1);

// ---- Dekodierung
Check("Spannung", Near(MiiBmsDecoder.PackVoltage([0x05, 0x00]), 320.0));
Check("Strom Entladen positiv", Near(MiiBmsDecoder.PackCurrent([0x07, 0xAC]), 20.0)); // 1964 = 2044-80 → +20 A
Check("SoC", Near(MiiBmsDecoder.SocAbsolute([0xD2]), 84.0));
Check("SoC Anzeige", Near(MiiBmsDecoder.SocDisplay([0xB4]), 90.0));
Check("VIN mit Vorbyte", MiiBmsDecoder.Vin([0x01, .. Encoding.ASCII.GetBytes("WVWZZZAAZLD012345")]) == "WVWZZZAAZLD012345");
Check("VIN zu kurz → null", MiiBmsDecoder.Vin(Encoding.ASCII.GetBytes("ABC")) is null);
Check("Zellspannung", Near(MiiBmsDecoder.CellVoltage([0x40, 0x00]), 4.0));
Check("Temperatur negativ", Near(MiiBmsDecoder.CellTemp([0xFF, 0x00]), -4.0));
Check("Zell-Mapping 0", MiiBmsDids.CellIndexFromDidIndex(0) == 0);
Check("Zell-Mapping 1", MiiBmsDids.CellIndexFromDidIndex(1) == 6);
Check("Zell-Mapping 14", MiiBmsDids.CellIndexFromDidIndex(14) == 1);
var all = Enumerable.Range(0, 84).Select(MiiBmsDids.CellIndexFromDidIndex).Distinct().Count();
Check("Mapping bijektiv (84 Zellen)", all == 84);

// ---- Sicherheitsfilter
Check("22xxxx erlaubt", Elm327Client.IsSafeManualCommand("22 02 8C"));
Check("2E gesperrt", !Elm327Client.IsSafeManualCommand("2E028C01"));
Check("10 03 gesperrt", !Elm327Client.IsSafeManualCommand("1003"));
Check("ATRV erlaubt", Elm327Client.IsSafeManualCommand("atrv"));
Check("ATMA gesperrt", !Elm327Client.IsSafeManualCommand("ATMA"));

// ---- i-MiEV / C-Zero / iOn (passives Mithören)
await IMievTests.RunAsync(Check);

// ---- Ende-zu-Ende über StreamTransport mit simuliertem ELM327
var sim = new FakeElm();
await using (var elm = new Elm327Client(new StreamTransport(sim.ToHost, sim.FromHost)))
{
    await elm.InitializeAsync();
    Check("Init / ATZ", elm.AdapterInfo?.Contains("ELM327") == true, elm.AdapterInfo ?? "");

    var snap = new BmsSnapshot();
    var reader = new BmsReader(elm);
    await reader.ReadSummaryAsync(snap);
    Check("E2E SoC", Near(snap.SocAbsolute, 84.0));
    Check("E2E Spannung", Near(snap.PackVoltage, 356.25));
    Check("E2E Strom", Near(snap.PackCurrent, -12.5));
    Check("E2E Temp", Near(snap.PackTemp, 18.5));
    Check("E2E Delta", Near(snap.CellVoltageDelta, (0x4180 - 0x4160) / 4096.0));

    await reader.ReadCellVoltagesAsync(snap);
    Check("E2E 84 Zellen gelesen", snap.CellVoltages.All(v => v.HasValue));
    var grp = new BmsSnapshot();
    await reader.ReadCellVoltageGroupAsync(grp, 1, 4);
    Check("Zellgruppe 2 (Zelle 2, 6, 10 …)", grp.CellVoltages.Count(v => v.HasValue) == 21
          && Enumerable.Range(0, 84).All(i => grp.CellVoltages[i].HasValue == (i % 4 == 1))
          && Near(grp.CellVoltages[5], snap.CellVoltages[5]!.Value));
    // Simulator liefert für DID-Index pi den Wert 3.9 V + pi mV → Zelle 6 (= DID-Index 1) muss 3.901 sein
    Check("E2E Zell-Zuordnung", Near(snap.CellVoltages[6], (0x3E66 + 4) / 4096.0, 1e-9), snap.CellVoltages[6]?.ToString() ?? "");

    await reader.ReadTemperaturesAsync(snap);
    Check("E2E Temps (NRC → leer)", snap.CellTemps[0] is not null && snap.CellTemps[15] is null);

    await reader.ReadCapacityAsync(snap);
    Check("E2E Kapazität", Near(snap.CapacityAh, 114.0) && Near(snap.SohPercent, 95.0), $"{snap.CapacityAh} Ah, {snap.SohPercent} %");
    Check("E2E Zell-SoH", Near(snap.CellSoh[0], 95.0));

    Check("E2E SoC Anzeige (Lademanagement)", Near(snap.SocDisplay, 90.0), snap.SocDisplay?.ToString() ?? "null");
    Check("E2E Flow Control 765/7CF", sim.Commands.Contains("ATFCSH765") && sim.Commands.Contains("ATFCSM1"));

    await reader.ReadVehicleInfoAsync(snap);
    Check("E2E VIN", snap.Vin == "VSSZZZAAZLD012345", snap.Vin ?? "null");

    var drive = new DriveSnapshot();
    var dr = new DriveReader(elm);
    await dr.ReadAsync(drive);
    Check("E2E Geschwindigkeit", Near(drive.SpeedKmh, 50));
    Check("E2E Motorleistung", Near(drive.MotorPowerKw, 20));
    Check("E2E Beschleunigung", Near(drive.AccelerationMs2, -0.5));
    Check("E2E Gang", Near(drive.Gear, 1));
    Check("E2E Außentemp", Near(drive.AmbientTempC, 20));
    Check("E2E Kilometerstand", Near(drive.OdometerKm, 12345));
    Check("E2E Fahrpedal nicht unterstützt", drive.PedalPercent is null && dr.PedalSupported == false);
    int before = sim.Commands.Count(c => c == "0149");
    await dr.ReadAsync(drive);
    Check("Fahrpedal nur einmal probiert", sim.Commands.Count(c => c == "0149") == before);

    var sp = await SohSampler.ReadAsync(elm, "Test");
    Check("SOH-Punkt gelesen", sp is not null && Near(sp.SocAbsolute, 84) && Near(sp.SocDisplay, 90)
          && Near(sp.OdometerKm, 12345) && Near(sp.AmbientC, 20) && Near(sp.BmsSohPercent, 95),
          sp is null ? "null" : $"{sp.SocAbsolute} {sp.SocDisplay} {sp.OdometerKm} {sp.AmbientC} {sp.BmsSohPercent}");
    Check("SOH-Punkt Zähler", sp is not null && Near(sp.AhCharged, 1_000_000 * 0.0018204444, 1e-6)
          && Near(sp.AhDischarged, 1_100_000 * 0.0018204444, 1e-6), $"{sp?.AhCharged} / {sp?.AhDischarged}");
    Check("Bordspannung lesen", Near(SohSampler.ParseVoltage("12.6V"), 12.6) && SohSampler.ParseVoltage("OK") is null);

    // ---- Recorder Ende-zu-Ende: echter Sampler, feste GPS-Position (2 s angefragt → 5 s)
    var recDir = Path.Combine(Path.GetTempPath(), "upmiigo-rec-" + Guid.NewGuid().ToString("N"));
    var recStore = new RecordingStore(recDir);
    var sampler = new VehicleSampler(elm, new BmsSnapshot()) { CellsEverySeconds = 60 };
    var gps = new FixedLocation { Latest = new GpsFix(52.52, 13.40, 30, 34, 5, DateTime.UtcNow) };
    var recorder = new Recorder(recStore, () => sampler, gps);
    using var recCts = new CancellationTokenSource();
    int recCount = 0;
    recorder.SampleRecorded += (_, _) =>
    {
        recCount++;
        gps.Latest = gps.Latest!.Value with { Lat = 52.52 + recCount * 0.001, TimeUtc = DateTime.UtcNow };
        if (recCount == 2) recCts.Cancel();
    };
    await recorder.RunAsync(2, recCts.Token);
    var recMeta = recStore.List().Single();
    var recSamples = recStore.LoadSamples(recMeta.Id);
    Check("Recorder 2 Messpunkte", recSamples.Count == 2 && recMeta.SampleCount == 2, recSamples.Count.ToString());
    Check("Recorder Endzeit gesetzt", recMeta.EndUtc is not null);
    Check("Recorder SoC Start", Near(recMeta.SocStart, 90));
    Check("Recorder Zellen wiederholt", recSamples[0][RecordChannels.Cell(0)].HasValue
          && recSamples[1][RecordChannels.Cell(0)] == recSamples[0][RecordChannels.Cell(0)]);
    Check("Zellen nur 1x gelesen", sim.Commands.Count(c => c == "221E40") == 2, sim.Commands.Count(c => c == "221E40").ToString()); // 1x vorher im Test, 1x Recorder
    Check("Zell-Intervall min. 60 s", new VehicleSampler(elm, new BmsSnapshot()) { CellsEverySeconds = 10 }.CellsEverySeconds == 60);
    Check("Intervall min. 5 s", recMeta.IntervalSeconds == 5);
    Check("Recorder GPS", Near(recSamples[0][RecordChannels.Lat], 52.52) && Near(recSamples[1][RecordChannels.Lat], 52.521));
    Check("Recorder Distanz ~111 m", Math.Abs(recMeta.DistanceKm - 0.111) < 0.002, recMeta.DistanceKm.ToString("F4"));
    Check("Recorder Speed", Near(recSamples[0][RecordChannels.Speed], 50) && Near(recMeta.MaxSpeedKmh, 50));
    Directory.Delete(recDir, true);

    try { await elm.ReadDidAsync(MiiBmsDids.Bms, 0xBEEF); Check("NO DATA → Exception", false); }
    catch (ObdException ex) { Check("NO DATA → Exception", ex.Message.Contains("NO DATA")); }
    Check("NO DATA zählt nicht als Verbindungsaussetzer", elm.ConsecutiveLinkErrors == 0 && elm.LinkErrorsWithin(TimeSpan.FromMinutes(2)) == 0
          && elm.LastLinkOkUtc is not null);
    Check("Verbindung lebt", !elm.IsLinkDead);
}

// ---- Aufzeichnung: Statistik, Speichern/Laden, Export (ohne Fahrzeug)
{
    var dir = Path.Combine(Path.GetTempPath(), "upmiigo-test-" + Guid.NewGuid().ToString("N"));
    var store = new RecordingStore(dir);
    var t0 = new DateTime(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);
    using (var w = store.Create(t0, 2))
    {
        for (int i = 0; i < 31; i++) // 60 s, 10 kW konstant, 0,01° Breite ≈ 1,11 km
        {
            var s = new RecordSample { TimeUtc = t0.AddSeconds(i * 2) };
            s[RecordChannels.Lat] = 50.0 + i * 0.01 / 30;
            s[RecordChannels.Lon] = 8.0;
            s[RecordChannels.GpsAcc] = 5;
            s[RecordChannels.PackKw] = i < 15 ? 10 : -10;
            s[RecordChannels.Soc] = 80 - i * 0.1;
            s[RecordChannels.Speed] = i;
            s[RecordChannels.Odometer] = 1000 + i * 0.04;
            if (i == 3) s[RecordChannels.Cell(5)] = 3.912;
            w.Append(s);
        }
        w.Complete(t0.AddSeconds(60));
    }
    var metas = store.List();
    var m = metas.Single();
    Check("Rec Name aus Startzeit", m.Name == RecordingMeta.DefaultName(t0.ToLocalTime()), m.Name);
    Check("Rec Anzahl", m.SampleCount == 31);
    Check("Rec Dauer", m.Duration == TimeSpan.FromSeconds(60));
    Check("Rec Distanz GPS", Math.Abs(m.DistanceKm - 1.112) < 0.01, m.DistanceKm.ToString("F3"));
    Check("Rec SoC Start/Ende", Near(m.SocStart, 80) && Near(m.SocEnd, 77, 1e-9));
    Check("Rec Max-Speed", Near(m.MaxSpeedKmh, 30));
    // 14 Intervalle à 10 kW, 1 Intervall 10→-10 (0), 15 Intervalle à -10 kW; je 2 s
    Check("Rec Energie entnommen", Math.Abs(m.EnergyUsedKWh - 14 * 10 * 2 / 3600.0) < 1e-9, m.EnergyUsedKWh.ToString("F5"));
    Check("Rec Energie rekuperiert", Math.Abs(m.EnergyRecoveredKWh - 15 * 10 * 2 / 3600.0) < 1e-9);
    Check("Rec Kilometerstand", Near(m.OdometerDistanceKm, 1.2, 1e-9));

    var samples = store.LoadSamples(m.Id);
    Check("Rec Laden", samples.Count == 31 && Near(samples[3][RecordChannels.Cell(5)], 3.912) && samples[4][RecordChannels.Cell(5)] is null);
    Check("Rec Neuberechnung", Math.Abs(RecordingStats.Recompute(m, samples).DistanceKm - m.DistanceKm) < 1e-9);

    var cum = RecordingSeries.CumulativeDistanceKm(samples);
    Check("Kumulierte Distanz", cum[0] == 0 && Math.Abs(cum[^1] - m.DistanceKm) < 1e-9 && cum[15] > cum[14]);
    var noGps = samples.Select((x, i) => { var n = new RecordSample { TimeUtc = x.TimeUtc }; n[RecordChannels.Odometer] = 1000 + i * 0.04; return n; }).ToList();
    Check("Distanz ohne GPS aus km-Stand", Math.Abs(RecordingSeries.CumulativeDistanceKm(noGps)[^1] - 1.2) < 1e-9);

    // GPS plausibel → GPS bleibt Hauptwert
    Check("Distanz: GPS passt zum km-Stand", !m.DistanceFromOdometer && Near(m.EffectiveDistanceKm, m.DistanceKm)
          && m.GpsSamples == 31, m.GpsSamples.ToString());

    // Fahrt ohne GPS (z. B. im Hintergrund ohne Standortzugriff gestartet): km-Stand ist Hauptwert
    var noGpsMeta = RecordingStats.Recompute(new RecordingMeta { Id = "x", StartUtc = t0, IntervalSeconds = 5 },
        Enumerable.Range(0, 120).Select(i =>
        {
            var n = new RecordSample { TimeUtc = t0.AddSeconds(i * 5) };
            n[RecordChannels.Odometer] = 68126 + (i >= 110 ? 5 : i / 22); // ganze km wie vom Auto
            n[RecordChannels.PackKw] = 10.3;
            return n;
        }));
    Check("Distanz ohne GPS = km-Stand", noGpsMeta.DistanceFromOdometer && Near(noGpsMeta.EffectiveDistanceKm, 5)
          && noGpsMeta.DistanceKm == 0 && noGpsMeta.GpsSamples == 0, noGpsMeta.EffectiveDistanceKm.ToString());
    Check("Verbrauch ohne GPS aus km-Stand", noGpsMeta.ConsumptionKWhPer100Km is { } cNo
          && Math.Abs(cNo - noGpsMeta.NetEnergyKWh / 5 * 100) < 1e-9, noGpsMeta.ConsumptionKWhPer100Km?.ToString("F1") ?? "null");

    // GPS nur mit schlechter Genauigkeit → zählt nicht, Diagramm-Achse ebenfalls aus km-Stand
    var badGps = noGps.Select((x, i) => { var n = new RecordSample { TimeUtc = x.TimeUtc }; n[RecordChannels.Odometer] = x[RecordChannels.Odometer];
                                          n[RecordChannels.Lat] = 50 + i * 0.001; n[RecordChannels.Lon] = 8; n[RecordChannels.GpsAcc] = 300; return n; }).ToList();
    Check("Ungenaues GPS → Achse aus km-Stand", Math.Abs(RecordingSeries.CumulativeDistanceKm(badGps)[^1] - 1.2) < 1e-9);

    // Regel: km-Stand nur, wenn GPS fehlt oder deutlich zu wenig zeigt (km-Stand hat ganze km)
    Check("Regel: GPS 0 / km 5 → km-Stand", DistanceChoice.UseOdometer(0, 5));
    Check("Regel: GPS 0,02 / km 1 → km-Stand", DistanceChoice.UseOdometer(0.02, 1));
    Check("Regel: GPS 4,2 / km 5 → GPS", !DistanceChoice.UseOdometer(4.2, 5));
    Check("Regel: GPS 0,8 / km 1 → GPS", !DistanceChoice.UseOdometer(0.8, 1));
    Check("Regel: GPS 60 / km 100 (Lücke) → km-Stand", DistanceChoice.UseOdometer(60, 100));
    Check("Regel: ohne km-Stand → GPS", !DistanceChoice.UseOdometer(0, null) && !DistanceChoice.UseOdometer(3, 0));

    // Standort nachreichen während der Fahrt
    var sw = new SwitchableLocationSource();
    Check("Standort-Umschalter leer", !sw.HasSource && sw.Latest is null);
    var fix = new GpsFix(50, 8, 30, 100, 5, t0);
    sw.Inner = new FixedLocation { Latest = fix };
    Check("Standort-Umschalter nachgereicht", sw.HasSource && sw.Latest == fix);

    Check("Farbe 0 = weiß", SpeedColorScale.Color(0, 100) == (255, 255, 255));
    Check("Farbe max = rot", SpeedColorScale.Color(100, 100) == (229, 57, 53) && SpeedColorScale.Color(150, 100) == (229, 57, 53));
    Check("Farbe 66 % = gelb", SpeedColorScale.Color(66, 100) == (253, 216, 53));

    var fl = RecordingSeries.FirstLastFix(samples);
    Check("Start-/Zielposition", fl is { } ff && Math.Abs(ff.Start.Lat - 50.0) < 1e-9 && Math.Abs(ff.End.Lat - 50.01) < 1e-6);
    m.StartPlace = "Musterstraße, Berlin";
    store.SaveMeta(m);
    Check("Ort gespeichert", store.TryLoadMeta(m.Id)!.StartPlace == "Musterstraße, Berlin"
          && RecordingStats.Recompute(m, samples).StartPlace == "Musterstraße, Berlin");

    store.Rename(m.Id, "Fahrt zur Arbeit");
    Check("Rec Umbenennen", store.TryLoadMeta(m.Id)!.Name == "Fahrt zur Arbeit");

    var csv = store.ExportCsv(m.Id, Path.Combine(dir, "export"));
    var lines = File.ReadAllLines(csv);
    Check("CSV Kopf (DE)", lines[0].StartsWith("\uFEFFZeit;") || lines[0].StartsWith("Zeit;"), lines[0][..Math.Min(40, lines[0].Length)]);
    Check("CSV nur benutzte Spalten", !lines[0].Contains("Fahrpedal") && lines[0].Contains("Zelle 6 [V]"));
    Check("CSV Dezimalkomma", lines[1].Contains("80,0"), lines[1]);
    Check("CSV Dateiname", Path.GetFileName(csv) == "UpMiiGo Fahrt zur Arbeit.csv");

    store.Delete(m.Id);
    Check("Rec Löschen", store.List().Count == 0);
    Directory.Delete(dir, true);
}

// ---- Billig-Klon (z. B. Veepeak BLE+): kein AT FC SH, kein AT AT
{
    var clone = new FakeElm { NoFlowControl = true };
    await using var elm = new Elm327Client(new StreamTransport(clone.ToHost, clone.FromHost));
    await elm.InitializeAsync();
    var snap = new BmsSnapshot();
    await new BmsReader(elm).ReadSummaryAsync(snap);
    Check("Klon: Init trotz ATAT1 = ?", elm.AdapterInfo?.Contains("ELM327") == true);
    Check("Klon: BMS lesbar", Near(snap.SocAbsolute, 84.0));
    Check("Klon: Anzeige-SoC (Einzel-Frame) trotzdem lesbar", Near(snap.SocDisplay, 90.0), snap.SocDisplay?.ToString() ?? "null");
    Check("Klon: FC als nicht unterstützt erkannt", !elm.FlowControlSupported);
    int fcshCount = clone.Commands.Count(c => c.StartsWith("ATFCSH"));
    await new BmsReader(elm).ReadSummaryAsync(snap);
    Check("Klon: FC nur einmal probiert", clone.Commands.Count(c => c.StartsWith("ATFCSH")) == fcshCount);
}

// ---- Verbindungsabriss wird erkannt
{
    var lost = new FakeElm();
    var lostElm = new Elm327Client(new StreamTransport(lost.ToHost, lost.FromHost));
    await lostElm.InitializeAsync();
    bool aliveBefore = !lostElm.IsLinkDead;
    await lostElm.DisposeAsync();                      // Socket weg (wie außer Reichweite)
    bool threw = false;
    try { await lostElm.SendRawAsync("ATRV"); } catch (Exception) { threw = true; }
    Check("Abriss: Verbindung gilt als tot", aliveBefore && lostElm.IsLinkDead && threw && lostElm.ConsecutiveLinkErrors == 1);
}

// ---- Einzelne Werte fehlen → Messpunkt trotzdem vollständig
{
    var nd = new FakeElm();
    nd.NoDataDids.Add(0x2A0B); // Akkutemperatur antwortet nicht
    await using var elm = new Elm327Client(new StreamTransport(nd.ToHost, nd.FromHost));
    await elm.InitializeAsync();
    var vs = new VehicleSampler(elm, new BmsSnapshot()) { CellsEverySeconds = 0 };
    var rs = new RecordSample { TimeUtc = DateTime.UtcNow };
    await vs.FillAsync(rs, CancellationToken.None);
    Check("NO DATA bei einem Wert bricht Messpunkt nicht ab", rs[RecordChannels.BatTemp] is null
          && Near(rs[RecordChannels.SocAbs], 84) && Near(rs[RecordChannels.Odometer], 12345) && Near(rs[RecordChannels.Speed], 50));

    // Lademanagement fällt aus → Anzeige-SoC höchstens 30 s alt
    var snap = new BmsSnapshot { SocDisplay = 81, SocDisplayReadUtc = DateTime.UtcNow.AddMinutes(-5) };
    nd.NoDataDids.Add(0x1DD0);
    await new BmsReader(elm).ReadSummaryAsync(snap);
    Check("Veralteter Anzeige-SoC wird nicht weitergeschrieben", snap.SocDisplay is null && Near(snap.SocAbsolute, 84));
}

// ---- Kartenfärbung
{
    var smp = new List<RecordSample>();
    for (int i = 0; i < 50; i++)
    {
        var x = new RecordSample { TimeUtc = DateTime.UtcNow.AddSeconds(i * 5) };
        x[RecordChannels.Speed] = i < 2 ? 0 : 50;
        x[RecordChannels.PackKw] = i % 10 - 3;          // -3 … +6 kW (Rekuperation)
        x[RecordChannels.Soc] = 80 - i * 0.2;
        x[RecordChannels.Gear] = 1;                      // konstant → trotzdem anbieten (wie im Diagramm)
        x[RecordChannels.Ambient] = i < 25 ? 5 : 6;      // nur 2 Stufen → trotzdem anbieten (wie im Diagramm)
        smp.Add(x);
    }
    var opts = TrackColoring.Available(smp).Select(o => o.Key).ToList();
    Check("Karte: sinnvolle Färbungen", opts[0] == "speed" && opts.Contains(RecordChannels.PackKw) && opts.Contains(RecordChannels.Soc)
          && opts.Contains("consumption") && opts.Contains(RecordChannels.Ambient) && opts.Contains(RecordChannels.Gear) && !opts.Contains(RecordChannels.BatTemp), string.Join(",", opts));
    var kw = TrackColoring.All.First(o => o.Key == RecordChannels.PackKw);
    var range = TrackColoring.Range(smp, kw);
    Check("Karte: Bereich mit Rekuperation", range.Diverging && range.Min < 0 && range.Max > 0, $"{range.Min:0.0} … {range.Max:0.0}");
    Check("Karte: negativ blau, 0 weiß", range.Color(range.Min) == ColorRange.Negative && range.Color(0) == ((byte)255, (byte)255, (byte)255));
    var soc = TrackColoring.Range(smp, TrackColoring.All.First(o => o.Key == RecordChannels.Soc));
    Check("Karte: SoC-Skala von Min bis Max", !soc.Diverging && soc.Min > 70 && soc.Max <= 80 && soc.Color(soc.Max).R == 229, $"{soc.Min:0.0} … {soc.Max:0.0}");
    Check("Karte: Geschwindigkeit ab 0", TrackColoring.Range(smp, TrackColoring.All[0]) is { Min: 0, Max: 50 });
    Check("Karte: Verbrauch", Near(TrackColoring.Consumption(smp[5]), 2.0 / 50 * 100) && TrackColoring.Consumption(smp[0]) is null);
}

// ---- Beschleunigungstest
{
    List<SprintRun> done = [];
    List<string> discarded = [];
    SprintDetector NewDet()
    {
        var d = new SprintDetector();
        d.RunCompleted += done.Add;
        d.RunDiscarded += discarded.Add;
        return d;
    }
    // 10 Hz, 2 s Stillstand, dann 3 m/s² (10,8 km/h pro s) bis 105 km/h, dann konstant
    void Drive(SprintDetector d, double accelKmhPerS, double startKmh = 0, double hz = 10, double vmax = 105)
    {
        var t0 = new DateTime(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 20; i++) d.Feed(i / hz, startKmh, 0, t0.AddSeconds(i / hz));
        for (int i = 0; i < 400; i++)
        {
            double t = 2.0 + i / hz;
            double v = Math.Min(vmax, startKmh + accelKmhPerS * (t - 2.0));
            d.Feed(t, Math.Floor(v), 50, t0.AddSeconds(t)); // Steuergerät liefert ganze km/h
        }
    }
    var det = NewDet();
    Drive(det, 10.8);
    Check("Sprint erkannt", done.Count == 1, $"{done.Count} / verworfen: {string.Join(", ", discarded)}");
    if (done.Count == 1)
    {
        var r = done[0];
        Check("Sprint 0–30", r.T30 is { } a30 && Math.Abs(a30 - 30 / 10.8) < 0.15, r.T30?.ToString("0.000") ?? "null");
        Check("Sprint 0–50", r.T50 is { } a50 && Math.Abs(a50 - 50 / 10.8) < 0.15, r.T50?.ToString("0.000") ?? "null");
        Check("Sprint 0–100", r.T100 is { } a100 && Math.Abs(a100 - 100 / 10.8) < 0.15, r.T100?.ToString("0.000") ?? "null");
        Check("Sprint Abtastrate", Math.Abs(r.SampleRateHz - 10) < 0.5, r.SampleRateHz.ToString("0.0"));
        Check("Sprint Leistung", Near(r.MaxPowerKw, 50));
        Check("Sprint Startzeit", Math.Abs((r.StartUtc - new DateTime(2026, 11, 21, 12, 0, 2, DateTimeKind.Utc)).TotalSeconds) < 0.15, r.StartUtc.ToString("HH:mm:ss.fff"));
        Check("Sprint Text", r.Summary().Contains("0–30: 2,8 s"), r.Summary());

        var dir = Path.Combine(Path.GetTempPath(), "upmiigo-sprint-" + Guid.NewGuid().ToString("N"));
        var st = new SprintStore(dir);
        st.Save(r);
        var back = st.List();
        Check("Sprint speichern/laden", back.Count == 1 && back[0].T50 == r.T50 && back[0].Samples.Count == r.Samples.Count);
        st.Delete(r.Id);
        Check("Sprint löschen", st.List().Count == 0);
        Directory.Delete(dir, true);
    }

    done.Clear(); discarded.Clear();
    var slow = NewDet();
    Drive(slow, 3.6, vmax: 50); // 1 m/s² → 0–30 in 8,3 s
    Check("Normales Anfahren verworfen", done.Count == 0 && discarded.Count >= 1, string.Join(", ", discarded));

    done.Clear(); discarded.Clear();
    var rolling = NewDet();
    Drive(rolling, 10.8, startKmh: 3);
    Check("Fliegender Start verworfen", done.Count == 0 && discarded.Any(x => x.Contains("Stillstand")), string.Join(", ", discarded));

    done.Clear(); discarded.Clear();
    var twice = NewDet();
    Drive(twice, 10.8);
    Drive(twice, 7.2);
    Check("Zwei Läufe nacheinander", done.Count == 2 && done[1].T30 is > 4 and < 4.4, done.Count > 1 ? done[1].T30?.ToString("0.00") ?? "" : done.Count.ToString());

    // Messschleife mit simuliertem Adapter (50 km/h konstant → kein Lauf)
    var fake = new FakeElm();
    await using var elm = new Elm327Client(new StreamTransport(fake.ToHost, fake.FromHost));
    await elm.InitializeAsync();
    var live = NewDet();
    int samples = 0;
    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
    try { await SprintSampler.RunAsync(elm, live, (v, p, hz) => samples++, cts.Token); } catch (OperationCanceledException) { }
    Check("Sprint-Messschleife liefert Werte", samples > 3 && live.State == SprintDetector.Phase.WaitingForStop, $"{samples} Messungen");
    Check("Sprint-Messschleife ohne Steuergerätewechsel", fake.Commands.Count(c => c.StartsWith("ATSH")) == 1);
    Check("Sprint-Messschleife: Status zurückgesetzt", !SprintLink.Armed && !SprintLink.Running);

    // Aufzeichnung während der Beschleunigungsmessung
    var vs = new VehicleSampler(elm, new BmsSnapshot()) { CellsEverySeconds = 60 };
    SprintLink.Armed = true;
    int before = fake.Commands.Count;
    var rs = new RecordSample { TimeUtc = DateTime.UtcNow };
    await vs.FillAsync(rs, CancellationToken.None);
    Check("Bereit: keine Zellen gelesen", !fake.Commands.Skip(before).Any(c => c == "221E40") && rs[RecordChannels.SocAbs] is not null);

    SprintLink.Running = true;
    SprintLink.Last = (77, 41.5, DateTime.UtcNow);
    before = fake.Commands.Count;
    var rr = new RecordSample { TimeUtc = DateTime.UtcNow };
    await vs.FillAsync(rr, CancellationToken.None);
    Check("Lauf: Aufzeichnung liest nichts selbst", fake.Commands.Count == before);
    Check("Lauf: Geschwindigkeit/Leistung aus Messschleife", Near(rr[RecordChannels.Speed], 77) && Near(rr[RecordChannels.MotorKw], 41.5)
          && Near(rr[RecordChannels.SocAbs], 84));
    SprintLink.Reset();
    before = fake.Commands.Count;
    await vs.FillAsync(new RecordSample { TimeUtc = DateTime.UtcNow.AddMinutes(2) }, CancellationToken.None);
    Check("Danach wieder Zellen", fake.Commands.Skip(before).Any(c => c == "221E40"));
}

// ---- SOH-Schätzung
{
    // Wahre Kapazität 108 Ah = 90 % von 120 Ah
    const double cap = 108;
    double ahC = 1000, ahD = 1200, km = 20000;
    var t0 = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);
    var pts = new List<SohPoint>();
    void Add(double soc, double hours, double? current = 0, string src = "Test")
        => pts.Add(new SohPoint { TimestampUtc = t0.AddHours(hours), Source = src, SocAbsolute = soc,
                                  AhCharged = ahC, AhDischarged = ahD, OdometerKm = km, PackCurrentA = current,
                                  KWhCharged = ahC * 0.35, KWhDischarged = ahD * 0.35, BmsSohPercent = 93 });

    Add(90, 0);
    var r0 = SohCalculator.Compute(pts);
    Check("SOH zu wenige Punkte", r0.SohPercent is null && r0.Reason is not null && Near(r0.BmsSohPercent, 93));

    ahD += cap * 0.10; km += 15; Add(80, 1);            // nur 10 % → kein Abschnitt
    Check("SOH < 20 % kein Abschnitt", SohCalculator.Compute(pts, 20).Pairs.Count == 0);
    Check("SOH Standard 10 % → Abschnitt", SohCalculator.DefaultMinDeltaSoc == 10 && SohCalculator.Compute(pts).Pairs.Count == 1);

    ahD += cap * 0.20; km += 30; Add(60, 2, current: 80); // unter Last → übersprungen
    ahD += cap * 0.05 - 0; Add(55, 2.1);               // Ruhe: 90 → 55 = 35 %
    ahC += cap * 0.30; Add(85, 8);                     // geladen: 55 → 85
    ahD += cap * 0.40 + 1.0; ahC += 1.0; km += 120; Add(45, 30); // Rekuperation 1 Ah
    var r = SohCalculator.Compute(pts, 20);
    Check("SOH Abschnitte", r.Pairs.Count == 3, r.Pairs.Count.ToString());
    Check("SOH Wert", Near(r.SohPercent, 90.0, 0.01), r.SohPercent?.ToString() ?? "null");
    Check("SOH Fehler klein bei exakten Daten", r.ErrorPp is > 0 and < 3.5, r.ErrorPp?.ToString() ?? "");
    Check("SOH Kapazität", Near(r.CapacityAh, 108, 0.01));
    Check("SOH Lastpunkt nicht verwendet", r.Pairs.All(p => p.From.PackCurrentA != 80 && p.To.PackCurrentA != 80));
    Check("SOH Format", SohCalculator.Format(r).StartsWith("90 % ± "), SohCalculator.Format(r));

    var step = SohCalculator.Step(pts[^2], pts[^1]);
    Check("SOH Schritt Strecke/Verbrauch", Near(step.DistanceKm, 120) && step.ConsumptionKWhPer100Km is > 0,
          $"{step.DistanceKm} km, {step.ConsumptionKWhPer100Km} kWh/100km");
    // Mit Packspannung: Energie aus Ah × Spannung (unabhängig vom kWh-Zähler)
    var pv0 = new SohPoint { TimestampUtc = t0, SocAbsolute = 80, AhCharged = 0, AhDischarged = 100, OdometerKm = 1000, PackVoltageV = 350, KWhCharged = 0, KWhDischarged = 1 };
    var pv1 = new SohPoint { TimestampUtc = t0.AddHours(1), SocAbsolute = 74, AhCharged = 1, AhDischarged = 107, OdometerKm = 1014.3, PackVoltageV = 340, KWhCharged = 0, KWhDischarged = 1.5 };
    var pvs = SohCalculator.Step(pv0, pv1);
    Check("Verbrauch aus Ah × Spannung", pvs.ConsumptionKWhPer100Km is { } pc && Math.Abs(pc - 6 * 345 / 1000.0 / 14.3 * 100) < 0.01,
          pvs.ConsumptionKWhPer100Km?.ToString("0.00") ?? "null");
    var charge = SohCalculator.Step(pts[^3], pts[^2]);
    Check("SOH Laden → kein Verbrauch", charge.ConsumptionKWhPer100Km is null && charge.DeltaSoc > 0);

    // Streuung: ein Ausreißer vergrößert den Fehlerbereich
    ahC += cap * 0.40 * 1.10; Add(85, 40);
    var r2 = SohCalculator.Compute(pts, 20);
    var r10 = SohCalculator.Compute(pts, 10);
    Check("SOH 10 %: mehr Abschnitte", r10.Pairs.Count > r2.Pairs.Count, $"{r10.Pairs.Count} vs {r2.Pairs.Count}");
    Check("SOH Streuung → größerer Fehler", r2.ErrorPp > r.ErrorPp, $"{r.ErrorPp:0.00} → {r2.ErrorPp:0.00}");

    // Zähler zurückgesetzt → neuer Anfang, kein Unsinn
    var reset = new List<SohPoint>(pts) { new() { TimestampUtc = t0.AddHours(50), SocAbsolute = 40, AhCharged = 1, AhDischarged = 1 } };
    Check("SOH Zähler-Reset ignoriert", SohCalculator.Compute(reset, 20).Pairs.Count == r2.Pairs.Count);

    // Gewichtung: großer Hub (40 %, 90 %) schlägt kleinen Hub (10 %, 70 %) deutlich
    var w = new List<SohPoint>
    {
        new() { TimestampUtc = t0, SocAbsolute = 90, AhCharged = 0, AhDischarged = 0 },
        new() { TimestampUtc = t0.AddHours(1), SocAbsolute = 50, AhCharged = 0, AhDischarged = 120 * 0.9 * 0.4 },
        new() { TimestampUtc = t0.AddHours(2), SocAbsolute = 40, AhCharged = 0, AhDischarged = 120 * 0.9 * 0.4 + 120 * 0.7 * 0.1 },
    };
    var rw = SohCalculator.Compute(w, 10);
    Check("SOH Gewichtung ΔSoC²", rw.Pairs.Count == 2 && rw.SohPercent is > 88 and < 89, rw.SohPercent?.ToString("0.00") ?? "null");
    Check("SOH Ø Verbrauch", SohCalculator.AverageConsumption(pts) is > 0, SohCalculator.AverageConsumption(pts)?.ToString("0.0") ?? "null");

    // Speicher
    var sohDir = Path.Combine(Path.GetTempPath(), "upmiigo-soh-" + Guid.NewGuid().ToString("N"));
    var st = new SohStore(Path.Combine(sohDir, "points.json"));
    Check("SOH Speicher leer", st.Load().Count == 0);
    Check("SOH Speichern", st.Add(pts[0]) && st.Add(pts[1]) && st.Load().Count == 2);
    var dup = new SohPoint { TimestampUtc = pts[1].TimestampUtc.AddMinutes(3), SocAbsolute = pts[1].SocAbsolute, AhCharged = 1, AhDischarged = 1, OdometerKm = pts[1].OdometerKm };
    Check("SOH Duplikat verworfen", !st.Add(dup) && st.Load().Count == 2);
    var loaded = st.Load()[1];
    Check("SOH Laden", Near(loaded.SocAbsolute, 80) && Near(loaded.AhDischarged, pts[1].AhDischarged!.Value) && loaded.Source == "Test");
    st.Clear();
    Check("SOH Zurücksetzen", st.Load().Count == 0);
    Directory.Delete(sohDir, true);
}


// ---- Fun Facts
{
    var ff = FunFacts.Build(40_075, 10_000, 9_000);
    Check("Fun Facts: alle 11 Fakten", ff.Count == 11, ff.Count.ToString());
    Check("Fun Facts: 1× Erde", ff[0].Icon == "🌍" && ff[0].Text.Contains("1,00"), ff[0].Text);
    Check("Fun Facts: Lichtjahre ohne Exponent", FunFacts.Tiny(5.285e-9, System.Globalization.CultureInfo.InvariantCulture) == "0.0000000053");
    Check("Fun Facts: ohne Daten leer", FunFacts.Build(null, null, null).Count == 0);
    Check("Fun Facts: nur km", FunFacts.Build(1000, null, null).Count == 7);
}

// ---- Ladekurve
{
    var t = new DateTime(2026, 11, 21, 10, 0, 0, DateTimeKind.Utc);
    var det = new ChargeDetector();
    var e1 = det.Feed(t, -20, 30);                       // fährt (Rekuperation) → kein Laden
    var e2 = det.Feed(t.AddSeconds(40), -20, 30);
    Check("Laden: Rekuperation während der Fahrt zählt nicht", e1 == ChargeDetector.Event.None && e2 == ChargeDetector.Event.None && !det.IsCandidate);
    det.Feed(t.AddSeconds(50), -20, null);               // steht, Motorsteuergerät schläft
    var e3 = det.Feed(t.AddSeconds(70), -20, null);
    var e4 = det.Feed(t.AddSeconds(80), -20, 0);
    Check("Laden: Start nach 30 s", e3 == ChargeDetector.Event.None && e4 == ChargeDetector.Event.Started && det.IsCharging);
    det.Feed(t.AddSeconds(150), -0.5, null);
    var e5 = det.Feed(t.AddSeconds(190), -0.5, null);    // erst 110 s ohne Strom
    var e6 = det.Feed(t.AddSeconds(220), null, null);    // 140 s → Ende
    Check("Laden: Ende nach 2 min ohne Strom", e5 == ChargeDetector.Event.None && e6 == ChargeDetector.Event.Ended && !det.IsCharging,
          $"{e5} {e6}");

    // Von Hand: Start sofort, kein automatisches Ende; nach Stopp erst nach Ladeende wieder erkennen
    var dm = new ChargeDetector();
    dm.ForceStart(t);
    var m1 = dm.Feed(t.AddMinutes(10), 0, null);                 // kein Strom, trotzdem kein Ende
    Check("Laden von Hand: kein Auto-Ende", m1 == ChargeDetector.Event.None && dm.IsCharging && dm.Manual);
    dm.ForceStop();
    dm.Feed(t.AddMinutes(11), -20, null);
    var m2 = dm.Feed(t.AddMinutes(12), -20, null);               // lädt weiter, aber gestoppt → nicht neu starten
    Check("Laden von Hand gestoppt: keine Neuerkennung bei weiterem Strom", m2 == ChargeDetector.Event.None && !dm.IsCandidate && !dm.IsCharging);
    dm.Feed(t.AddMinutes(13), 0, null);                          // Ladeende
    dm.Feed(t.AddMinutes(20), -20, null);
    var m3 = dm.Feed(t.AddMinutes(20.6), -20, null);
    Check("Laden von Hand gestoppt: nächster Ladevorgang wird erkannt", m3 == ChargeDetector.Event.Started && !dm.Manual);

    // Fehlende Stromwerte (keine Antwort) setzen den Start-Zähler nicht zurück
    var det2 = new ChargeDetector();
    det2.Feed(t, -30, null);
    det2.Feed(t.AddSeconds(10), null, null);
    det2.Feed(t.AddSeconds(20), null, null);
    var e7 = det2.Feed(t.AddSeconds(30), -30, 0);
    Check("Laden: Aussetzer beim Strom unterbricht den Start nicht", e7 == ChargeDetector.Event.Started, $"{e7}");

    // ---- Fahrt: Start- und Ende-Erkennung
    var ts = new TripStartDetector();
    bool s1 = ts.Feed(8), s2 = ts.Feed(null), s3 = ts.Feed(6), s4 = ts.Feed(7);
    Check("Fahrt: Start nach 2× ≥ 5 km/h, Aussetzer setzt zurück", !s1 && !s2 && !s3 && s4);
    var te = new TripEndDetector();
    bool q1 = te.Feed(t, 50, null, 20);
    bool q2 = te.Feed(t.AddMinutes(2), null, null, null);        // Auto schläft
    bool q3 = te.Feed(t.AddMinutes(3.1), null, null, null);
    Check("Fahrt: Ende 3 min nach letzter Antwort", !q1 && !q2 && q3 && te.Reason == "silent", te.Reason ?? "");
    var te2 = new TripEndDetector();
    te2.Feed(t, 0, null, 0.3);
    bool q4 = te2.Feed(t.AddMinutes(30), 0, null, 0.3);            // wach, steht – manuelle Aufzeichnung läuft weiter
    var te3 = new TripEndDetector();
    te3.Feed(t, null, null, -25);
    bool q5 = te3.Feed(t.AddMinutes(30), null, null, -25);         // lädt (manuell) – läuft weiter
    var te4 = new TripEndDetector { EndWhenStanding = true };
    te4.Feed(t, 30, null, 10);
    bool q6 = te4.Feed(t.AddMinutes(9), 0, null, 2);
    bool q7 = te4.Feed(t.AddMinutes(10.5), 0, null, 2);
    Check("Fahrt: manuell kein Ende bei Stehen/Laden", !q4 && !q5);
    Check("Fahrt: automatisch Ende nach 10 min Stehen", !q6 && q7 && te4.Reason == "standing", te4.Reason ?? "");
    var te5 = new TripEndDetector();
    te5.Feed(t, null, null, null);
    bool q8 = te5.Feed(t.AddMinutes(5), null, 40, null);           // Adapter weg, GPS fährt
    Check("Fahrt: GPS-Bewegung hält Aufzeichnung am Leben", !q8);

    // Recorder beendet sich selbst, wenn das Auto nicht mehr antwortet
    var arDir = Path.Combine(Path.GetTempPath(), "upmiigo-ar-" + Guid.NewGuid().ToString("N"));
    var arStore = new RecordingStore(arDir);
    var arClock = t;
    var ar = new Recorder(arStore, () => null, new FixedLocation()) { AutoEnd = new TripEndDetector() };
    using (var arCts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
        await ar.RunAsync(5, arCts.Token, () => arClock = arClock.AddSeconds(5));
    var arMeta = arStore.List().Single();
    Check("Recorder: Ende ohne Fahrzeugdaten nach ~3 min", ar.AutoEndReason == "silent" && arMeta.EndUtc is not null
          && arMeta.Duration.TotalMinutes is >= 2.9 and <= 3.5, $"{ar.AutoEndReason} {arMeta.Duration}");
    Directory.Delete(arDir, true);

    // Kennzahlen
    var cs = new List<RecordSample>();
    for (int i = 0; i <= 60; i++)                        // 30 min, alle 30 s
    {
        var x = new RecordSample { TimeUtc = t.AddSeconds(i * 30) };
        x[RecordChannels.PackKw] = i < 60 ? -30 : -5;
        x[RecordChannels.Soc] = 8 + i * 1.5;             // 8 % → 98 %
        x[RecordChannels.BatTemp] = 15 + i * 0.2;
        cs.Add(x);
    }
    var st = ChargeStats.Compute(cs);
    Check("Laden: Energie", Near(st.EnergyKWh, 30 * (59.0 * 30 / 3600) + (30 + 5) / 2.0 * (30 / 3600.0), 1e-6), $"{st.EnergyKWh:0.000}");
    Check("Laden: Spitze/DC/Dauer", Near(st.PeakKw, 30) && st.IsDc && st.Duration == TimeSpan.FromMinutes(30) && st.Kind == "DC");
    Check("Laden: SoC/Temperatur", Near(st.SocStart, 8) && Near(st.SocEnd, 98) && Near(st.TempStart, 15) && Near(st.TempEnd, 27, 1e-9));
    // 10 % zuletzt bei i=1 (9.5) → 80 % erstmals bei i=48 (80) → 47 × 30 s
    Check("Laden: 10→80 %", Near(st.Minutes10To80, 47 * 0.5), $"{st.Minutes10To80}");
    Check("Laden: AC unter 7,5 kW", !ChargeStats.Compute([.. cs.Select(c => { var y = new RecordSample { TimeUtc = c.TimeUtc }; y[RecordChannels.PackKw] = -7; return y; })]).IsDc);

    // Überwachung mit simuliertem Adapter und Testuhr
    var now = t;
    var fake = new FakeElm { CurrentA = () => (now - t).TotalMinutes is >= 1 and < 11 ? -40 : 0.2 };
    fake.NoDataDids.Add(0xF40D);                         // Motorsteuergerät schläft
    await using var elm = new Elm327Client(new StreamTransport(fake.ToHost, fake.FromHost));
    await elm.InitializeAsync();
    var dir = Path.Combine(Path.GetTempPath(), "upmiigo-charge-" + Guid.NewGuid().ToString("N"));
    var store = new RecordingStore(dir);
    var mon = new ChargeMonitor(store, () => now) { StopWhenIdle = true, Delay = (d, _) => { now += d; return Task.CompletedTask; } };
    int started = 0, finished = 0;
    mon.Started += _ => started++;
    mon.Finished += _ => finished++;
    await mon.RunAsync(elm, new BmsSnapshot(), CancellationToken.None);
    var list = store.List();
    var smp = list.Count == 1 ? store.LoadSamples(list[0].Id) : [];
    var cst = ChargeStats.Compute(smp);
    Check("Laden: Monitor zeichnet einen Vorgang auf", started == 1 && finished == 1 && list.Count == 1, $"{started}/{finished}/{list.Count}");
    Check("Laden: Aufzeichnung ab Erkennungsbeginn", smp.Count > 0 && smp[0].TimeUtc == t.AddMinutes(1) && list[0].Name.StartsWith("Laden "),
          smp.Count > 0 ? smp[0].TimeUtc.ToString("HH:mm:ss") : "-");
    Check("Laden: Dauer ≈ 10 min, ~14 kW, DC", cst.Duration.TotalMinutes is > 9.5 and < 10.5 && cst.PeakKw is > 14 and < 14.5 && cst.IsDc,
          $"{cst.Duration.TotalMinutes:0.0} min, {cst.PeakKw:0.0} kW");
    Check("Laden: keine Punkte nach dem Ende", smp.Count > 0 && smp[^1].TimeUtc <= list[0].EndUtc, smp.Count > 0 ? $"{smp[^1].TimeUtc:HH:mm:ss}" : "");
    Check("Laden: Ende = letzter Ladezeitpunkt", list[0].EndUtc is { } eu && eu < t.AddMinutes(11.1) && eu >= t.AddMinutes(10.8), $"{list[0].EndUtc:HH:mm:ss}");

    // Hintergrund: ohne Ladung gibt der Monitor nach 3 min auf
    var now2 = t;
    var idle = new FakeElm { CurrentA = () => 3 };
    await using var elm2 = new Elm327Client(new StreamTransport(idle.ToHost, idle.FromHost));
    await elm2.InitializeAsync();
    var mon2 = new ChargeMonitor(new RecordingStore(dir + "-2"), () => now2) { StopWhenIdle = true, Delay = (d, _) => { now2 += d; return Task.CompletedTask; } };
    await mon2.RunAsync(elm2, new BmsSnapshot(), CancellationToken.None);
    Check("Laden: Hintergrund gibt ohne Ladung auf", (now2 - t).TotalMinutes is >= 3 and < 3.5, $"{(now2 - t).TotalMinutes:0.0} min");
    // Von Hand: Start ohne Ladestrom, kein Auto-Ende, Stopp per Knopf
    var now3 = t;
    var idle3 = new FakeElm { CurrentA = () => 3 };
    await using var elm3 = new Elm327Client(new StreamTransport(idle3.ToHost, idle3.FromHost));
    await elm3.InitializeAsync();
    var store3 = new RecordingStore(dir + "-3");
    using var cts3 = new CancellationTokenSource();
    ChargeMonitor? mon3 = null;
    bool reqStart = false, reqStop = false;
    mon3 = new ChargeMonitor(store3, () => now3)
    {
        Delay = (d, _) =>
        {
            now3 += d;
            var el = (now3 - t).TotalMinutes;
            if (el >= 1 && !reqStart) { reqStart = true; mon3!.RequestManualStart(); }
            if (el >= 6 && !reqStop) { reqStop = true; mon3!.RequestManualStop(); }
            if (el >= 9) cts3.Cancel();
            return Task.CompletedTask;
        }
    };
    await mon3.RunAsync(elm3, new BmsSnapshot(), cts3.Token);
    var l3 = store3.List();
    Check("Laden von Hand: ein Vorgang, ~5 min, Ende per Knopf", l3.Count == 1 && l3[0].Duration.TotalMinutes is >= 4.8 and <= 5.2
          && store3.LoadSamples(l3[0].Id).Count >= 25, l3.Count == 1 ? $"{l3[0].Duration} {store3.LoadSamples(l3[0].Id).Count}" : l3.Count.ToString());
    try { Directory.Delete(dir, true); Directory.Delete(dir + "-2", true); Directory.Delete(dir + "-3", true); } catch { }
}

// ---- Anonymer SOH-Vergleich
{
    Check("Teilen: km auf 1000 gerundet", SohShare.RoundKm(41499) == 41000 && SohShare.RoundKm(41500) == 42000);
    Check("Teilen: SOH auf 0,5 gerundet", SohShare.RoundSoh(93.27) == 93.5 && SohShare.RoundSoh(93.2) == 93.0);
    Check("Teilen: Plausibilität", SohShare.IsPlausible(90, 50000) && !SohShare.IsPlausible(40, 50000) && !SohShare.IsPlausible(90, 900000));
    Check("Teilen: ohne Schätzung nichts", SohShare.BuildData([], 10) is null);

    var t0 = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);
    // 108 Ah bei 90 % SoC-Hub → 120 Ah → SOH 100 %; danach 54 Ah bei 50 % → 108 Ah → 90 %
    var pts = new List<SohPoint>
    {
        new() { TimestampUtc = t0, SocAbsolute = 95, AhCharged = 0, AhDischarged = 0, OdometerKm = 41200, PackCurrentA = 0 },
        new() { TimestampUtc = t0.AddHours(5), SocAbsolute = 5, AhCharged = 0, AhDischarged = 108, OdometerKm = 41450, PackCurrentA = 0, BmsSohPercent = 96.4 },
    };
    var d = SohShare.BuildData(pts, 10);
    Check("Teilen: Datensatz gebaut", d is not null && d.Soh == 100 && d.Km == 41000 && d.BmsSoh == 96 && d.Battery == SohShare.BatteryVariant,
          d is null ? "null" : $"{d.Soh} {d.Km} {d.BmsSoh}");
    var json = d is null ? "" : SohShare.ReportJson("id1", "geheim", d);
    Check("Teilen: JSON ohne FIN/Ort", json.Contains("\"km\":41000") && json.Contains("\"soh\":100") && !json.Contains("Vin") && !json.Contains("lat"), json);

    var now = t0.AddDays(1);
    Check("Teilen: neuer Wert → senden", d is not null && SohShare.NeedsUpload(d, null, null, now));
    var fp = d is null ? "" : SohShare.Fingerprint(d);
    Check("Teilen: unverändert → nicht senden", d is not null && !SohShare.NeedsUpload(d, fp, now.AddDays(-1), now));
    Check("Teilen: nach 7 Tagen auffrischen", d is not null && SohShare.NeedsUpload(d, fp, now.AddDays(-8), now));
    Check("Teilen: geändert, aber heute schon gesendet → warten", d is not null && !SohShare.NeedsUpload(d, "alt", now.AddHours(-5), now));
    Check("Teilen: geändert, gestern gesendet → senden", d is not null && SohShare.NeedsUpload(d, "alt", now.AddDays(-1), now));
    var jit = SohShare.JitterKm("0123456789abcdef0123456789abcdef", 41000);
    Check("Teilen: Versatz wie Server", jit == 41215, jit.ToString()); // gleicher Wert in server/test/api.test.js
    Check("Teilen: Versatz im 1.000-km-Bereich und nie negativ",
        Enumerable.Range(0, 200).All(i => SohShare.JitterKm(SohShare.NewToken(16), 41000) is >= 40500 and < 41500)
        && SohShare.JitterKm("x", 0) >= 0);

    var parsed = SohShare.ParsePoints("{\"points\":[[41000,93.5],[12000,99],[5000,20],[1]],\"count\":4}");
    Check("Teilen: Punkte gelesen, Unsinn verworfen", parsed.Count == 2 && parsed[0] == new SohComparePoint(41000, 93.5), parsed.Count.ToString());

    Check("Adapter: OBDLink LX", AdapterModels.Normalize("OBDLink LX") == "obdlink-lx");
    Check("Adapter: OBDLink MX+", AdapterModels.Normalize("OBDLink MX+") == "obdlink-mx");
    Check("Adapter: Veepeak", AdapterModels.Normalize("VEEPEAK") == "veepeak");
    Check("Adapter: Vgate iCar", AdapterModels.Normalize("IOS-Vlink") == "vgate-icar");
    Check("Adapter: Klon", AdapterModels.Normalize("OBDII") == "elm327-generic");
    Check("Adapter: eigener Name → other", AdapterModels.Normalize("Annas Auto") == "other" && AdapterModels.Normalize(null) == "other");
    Check("Adapter: nur bekannte Schlüssel", new[] { "OBDLink CX", "vLinker MC", "x", "ELM327 v1.5" }
        .All(n => AdapterModels.Keys.Contains(AdapterModels.Normalize(n))));
    var da = SohShare.BuildData(pts, 10, "Annas OBDLink LX", false);
    var ja = da is null ? "" : SohShare.ReportJson("id1", "geheim", da);
    Check("Teilen: Adaptermodell statt Name", ja.Contains("\"adapter\":\"obdlink-lx\"") && ja.Contains("\"adapter_conn\":\"classic\"") && !ja.Contains("Anna"), ja);
    Check("Teilen: Adapterwechsel → neu senden", d is not null && da is not null && SohShare.Fingerprint(d) != SohShare.Fingerprint(da));

    var yNow = new DateTime(2026, 11, 22, 0, 0, 0, DateTimeKind.Utc);
    Check("Jahr: FIN-Stelle 10 = M → 2021", VinYear.ModelYear("WVWZZZAAZMD012345", yNow) == 2021);
    Check("Jahr: FIN L → 2020, K → 2019, T → 2026", VinYear.ModelYear("vsszzzaazld012345", yNow) == 2020
        && VinYear.ModelYear("WVWZZZAAZKD012345", yNow) == 2019 && VinYear.ModelYear("WVWZZZAAZTD012345", yNow) == 2026);
    Check("Jahr: FIN V → 2027 (laufendes + 1), W → 1998", VinYear.ModelYear("WVWZZZAAZVD012345", yNow) == 2027
        && VinYear.ModelYear("WVWZZZAAZWD012345", yNow) == 1998);
    Check("Jahr: FIN ungültig → keins", VinYear.ModelYear("WVWZZZAAZ0D012345", yNow) is null
        && VinYear.ModelYear("ZU KURZ", yNow) is null && VinYear.ModelYear(null, yNow) is null);
    Check("Jahr: Erstzulassung vor FIN-Modelljahr", SohShare.ShareYear(2022, 2021, yNow) == 2022 && SohShare.ShareYear(null, 2021, yNow) == 2021);
    Check("Jahr: unplausibel → nicht senden", SohShare.ShareYear(2012, null, yNow) is null && SohShare.ShareYear(2028, null, yNow) is null
        && SohShare.ShareYear(null, 1998, yNow) is null && SohShare.ShareYear(null, null, yNow) is null);
    Check("Akku: Erkennung über BMS-Kapazität", BatteryVariants.Detect(48.5, 2021) == BatteryVariants.Gen1
        && BatteryVariants.Detect(96, 2016) == BatteryVariants.Gen2);
    Check("Akku: Erkennung über FIN-Modelljahr", BatteryVariants.Detect(null, 2019) == BatteryVariants.Gen1
        && BatteryVariants.Detect(null, 2020) == BatteryVariants.Gen2 && BatteryVariants.Detect(null, null) is null);
    Check("Akku: Handauswahl vor Erkennung, sonst 36,8 kWh", BatteryVariants.Effective("18.7kWh", "36.8kWh") == BatteryVariants.Gen1
        && BatteryVariants.Effective(null, "18.7kWh") == BatteryVariants.Gen1 && BatteryVariants.Effective("x", null) == BatteryVariants.Gen2);
    try
    {
        BatteryVariants.Current = BatteryVariants.Gen1;
        var g1 = SohShare.BuildData(pts, 10);
        var r1 = SohCalculator.Compute(pts, 10);
        var r2 = SohCalculator.Compute(pts, 10, nominalAh: 120);
        Check("Akku 18,7 kWh: Variante im Upload", g1 is null || g1.Battery == "18.7kWh", g1?.Battery ?? "null");
        Check("Akku 18,7 kWh: SOH gegen 50 Ah", r1.SohPercent is { } a1 && r2.SohPercent is { } a2 && Math.Abs(a1 / a2 - 2.4) < 1e-9,
            $"{r1.SohPercent} {r2.SohPercent}");
        Check("Akku 18,7 kWh: BMS-SOH aus Kapazität", SohCalculator.Compute(
            [new SohPoint { TimestampUtc = t0, BmsCapacityAh = 45, BmsSohPercent = 37.5 }], 10).BmsSohPercent is { } bs && Math.Abs(bs - 90) < 1e-9);
        Check("Akku 18,7 kWh: Nennkapazität 50 Ah", MiiBmsDids.NominalCapacityAh == 50 && FunFacts.UsableBatteryKWh < 20);
    }
    finally
    {
        BatteryVariants.Current = BatteryVariants.Gen2;
    }
    var dy = SohShare.BuildData(pts, 10, year: 2021);
    var jy = dy is null ? "" : SohShare.ReportJson("i", "s", dy);
    Check("Jahr: nur das Jahr im JSON", jy.Contains("\"year\":2021") && !jy.Contains("WVW"), jy);
    Check("Jahr: Änderung → neu senden", d is not null && dy is not null && SohShare.Fingerprint(d) != SohShare.Fingerprint(dy));
    var py = SohShare.ParsePoints("{\"points\":[[41000,93.5,2021],[12000,99,null],[5000,95,1990],[8000,97]],\"count\":4}");
    Check("Jahr: Punkte mit Jahr gelesen", py.Count == 4 && py[0].Year == 2021 && py[1].Year is null && py[2].Year is null && py[3].Year is null,
        string.Join(";", py));

    var tok = SohShare.NewToken(16);
    Check("Teilen: Kennung 32 Hex-Zeichen", tok.Length == 32 && tok.All(Uri.IsHexDigit) && tok != SohShare.NewToken(16));
}

// ---------------------------------------------------------------- Übersetzungen
{
    Console.WriteLine("\n== Übersetzungen ==");
    Check("Ohne Sprache: Deutsch", Loc.T("Verbinden") == "Verbinden" && Loc.Tf("{0:0.0} kW", 1.5) == "1,5 kW");

    // Übersetzungsdateien im Projekt suchen (Assets/i18n/*.json). Die Build-Ausgabe kann außerhalb
    // des Repos liegen (Directory.Build.props → C:\Build\…), deshalb auch vom Arbeitsverzeichnis
    // und vom Ort dieser Quelldatei aus aufwärts suchen.
    static string? FindI18n(string? start)
    {
        for (var d = start is null ? null : new DirectoryInfo(start); d is not null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "src", "MiiBmsReader", "Assets", "i18n");
            if (Directory.Exists(p)) return p;
        }
        return null;
    }
    static string SourceDir([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path) ?? "";
    var i18n = FindI18n(AppContext.BaseDirectory) ?? FindI18n(Environment.CurrentDirectory) ?? FindI18n(SourceDir());
    Check("Übersetzungsordner gefunden", i18n is not null);
    foreach (var file in i18n is null ? [] : Directory.GetFiles(i18n, "*.json"))
    {
        var name = Path.GetFileName(file);
        Dictionary<string, string> map;
        try { map = Loc.Parse(File.ReadAllText(file)); }
        catch (Exception ex) { Check($"{name}: gültiges JSON", false, ex.Message); continue; }
        Check($"{name}: gültiges JSON", map.Count > 0, map.Count.ToString());

        // Platzhalter ({0}, {1:0.0} …) müssen in Übersetzung und Original gleich sein
        var ph = new System.Text.RegularExpressions.Regex(@"(?<!\{)\{\d+[^}]*\}");
        var bad = map.Where(kv => !kv.Key.StartsWith('_') &&
                                  !ph.Matches(kv.Key).Select(m => m.Value).Order()
                                     .SequenceEqual(ph.Matches(kv.Value).Select(m => m.Value).Order()))
                     .Select(kv => kv.Key).ToList();
        Check($"{name}: Platzhalter vollständig", bad.Count == 0, string.Join(" | ", bad.Take(3)));

        // Jede Übersetzung muss sich formatieren lassen
        var fmtArgs = Enumerable.Range(0, 10).Select(i => (object?)i).ToArray(); // ganze Zahlen: passen zu X, F1, 0.0 …
        var broken = map.Where(kv => !kv.Key.StartsWith('_') && kv.Key.Contains('{'))
                        .Where(kv => { try { _ = string.Format(kv.Value, fmtArgs); return false; } catch (FormatException) { return true; } })
                        .Select(kv => kv.Key).ToList();
        Check($"{name}: Format gültig", broken.Count == 0, string.Join(" | ", broken.Take(3)));

        Loc.Set("en", System.Globalization.CultureInfo.GetCultureInfo("en-GB"), File.ReadAllText(file));
        Check($"{name}: Übersetzung aktiv", Loc.T("Verbinden") != "Verbinden" && Loc.Tf("{0:0.0} kW", 1.5) == "1.5 kW",
              Loc.T("Verbinden"));
        Loc.Set("de", System.Globalization.CultureInfo.GetCultureInfo("de-DE"), null);
    }
}

// ---- Update-Hinweis (download/version.json von upmiigo.de)
{
    var upd = AppUpdate.Parse("""
        { "versionCode": 997444, "versionName": "1.3",
          "apk": "https://upmiigo.de/download/upmiigo-1.3.apk", "sha256": "e7fa3dbb",
          "size": 31959900, "minSdk": 26, "published": "2026-11-24",
          "page": "https://upmiigo.de/#bezug", "pageEn": "https://upmiigo.de/en/#get" }
        """);
    Check("Update: gelesen", upd is { VersionCode: 997444, VersionName: "1.3", Size: 31959900, MinSdk: 26, Sha256: "e7fa3dbb" });
    Check("Update: Datum", upd?.Published == new DateTime(2026, 11, 24));
    Check("Update: Download-Seite de", upd?.DownloadUrl(german: true) == "https://upmiigo.de/#bezug");
    Check("Update: Download-Seite en", upd?.DownloadUrl(german: false) == "https://upmiigo.de/en/#get");
    Check("Update: neuer → Hinweis", AppUpdate.IsNewer(upd, 997000, 34));
    Check("Update: gleich → nichts", !AppUpdate.IsNewer(upd, 997444, 34));
    Check("Update: älter → nichts", !AppUpdate.IsNewer(upd, 998000, 34));
    Check("Update: Android zu alt → nichts", !AppUpdate.IsNewer(upd, 997000, 25));
    Check("Update: null → nichts", !AppUpdate.IsNewer(null, 1, 34));
    Check("Update: Popup beim ersten Mal", AppUpdate.ShouldPopup(upd, 997000, 34, 0));
    Check("Update: Popup nur einmal je Version", !AppUpdate.ShouldPopup(upd, 997000, 34, 997444));
    Check("Update: Popup wieder bei noch neuerer Version", AppUpdate.ShouldPopup(upd, 997000, 34, 996000));
    var minimal = AppUpdate.Parse("""{"versionCode":"42","apk":"https://x.de/a.apk"}""");
    Check("Update: minimal (Code als Text, ohne Name/Seiten)", minimal is { VersionCode: 42, VersionName: "42", MinSdk: 0, Page: null, Size: null, Published: null });
    Check("Update: ohne Seite → APK direkt", minimal?.DownloadUrl(true) == "https://x.de/a.apk");
    Check("Update: nur page → auch für en", AppUpdate.Parse("""{"versionCode":1,"apk":"https://x.de/a.apk","page":"https://x.de/"}""")?.DownloadUrl(false) == "https://x.de/");
    Check("Update: http-Seite ignoriert", AppUpdate.Parse("""{"versionCode":1,"apk":"https://x.de/a.apk","page":"http://x.de/"}""")?.Page is null);
    Check("Update: http-APK abgelehnt", AppUpdate.Parse("""{"versionCode":42,"apk":"http://x.de/a.apk"}""") is null);
    Check("Update: ohne versionCode abgelehnt", AppUpdate.Parse("""{"apk":"https://x.de/a.apk"}""") is null);
    Check("Update: kaputtes JSON", AppUpdate.Parse("<html>") is null);
    Check("Update: Liste statt Objekt", AppUpdate.Parse("[1,2]") is null);
}

// ---- Video-Export: Zeitraffer, Interpolation, Kartenausschnitt
{
    Console.WriteLine("\n== Video ==");
    var t0 = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
    RecordSample Vs(int sec, double? lat, double? lon, double? soc = null, double? kmh = null, double acc = 5, double? gear = null)
    {
        var s = new RecordSample { TimeUtc = t0.AddSeconds(sec) };
        s[RecordChannels.Lat] = lat; s[RecordChannels.Lon] = lon; s[RecordChannels.GpsAcc] = acc;
        s[RecordChannels.Soc] = soc; s[RecordChannels.Speed] = kmh; s[RecordChannels.Gear] = gear;
        return s;
    }

    Check("Video: 1080p quer/hoch", TripVideoOptions.SizeCandidates((16, 9), 1080)[0] == (1920, 1080)
                                     && TripVideoOptions.SizeCandidates((9, 16), 1080)[0] == (1080, 1920));
    Check("Video: 4:5 und 1:1", TripVideoOptions.SizeCandidates((4, 5), 1080)[0] == (1080, 1350)
                                 && TripVideoOptions.SizeCandidates((1, 1), 720)[0] == (720, 720));
    var cand = TripVideoOptions.SizeCandidates((16, 9), 1080);
    Check("Video: Größen gerade, Rückfall auf 720 und 480", cand.All(c => c.W % 2 == 0 && c.H % 2 == 0)
          && cand.Contains((1280, 720)) && cand.Contains((1920, 1088)) && cand[^1].H == 480, string.Join(" ", cand));
    Check("Video: keine größere Auflösung als gewählt", TripVideoOptions.SizeCandidates((16, 9), 720).All(c => c.H <= 720));
    Check("Video: Länge begrenzt", new TripVideoOptions { Seconds = 20 }.FrameCount == 600
          && new TripVideoOptions { Seconds = 1 }.FrameCount == 150 && new TripVideoOptions { Seconds = 9999 }.FrameCount == 9000);

    var ser = new InterpolatedSeries([0, 10, 500], [1, 3, 9]);
    Check("Video: interpoliert", Near(ser.At(5), 2) && Near(ser.At(10), 3));
    Check("Video: Lücke → kein Wert", new InterpolatedSeries([0, 10, 500], [1, 3, 9], 60).At(200) is null);
    Check("Video: Lücke > 60 s bei 5-s-Intervall", new InterpolatedSeries([0, 5, 10, 15, 200], [1, 1, 1, 1, 1]).At(100) is null);
    Check("Video: 1-min-Intervall ist keine Lücke", Near(new InterpolatedSeries([0, 60, 120, 180], [0, 6, 12, 18]).At(90), 9));
    Check("Video: Stufen", Near(new InterpolatedSeries([0, 10], [0, 1], step: true).At(9), 0));

    var trip = new List<RecordSample>
    {
        Vs(0, null, null, 81), // noch kein GPS
        Vs(10, 48.00, 11.00, 80, 0, gear: 0), Vs(15, 48.001, 11.00, 80, 50, gear: 1),
        Vs(20, 48.50, 11.90, 79, 50, acc: 400), // ungenau → nicht im Track
        Vs(25, 48.002, 11.002, 78, 100, gear: 1),
        Vs(24, 10, 10, 1), // Uhr zurückgestellt → ignoriert
        Vs(30, 48.002, 11.004, 77, 0, gear: 1),
    };
    var speedOpt = TrackColoring.All[0];
    var tl = TripTimeline.Create(trip, speedOpt, ["soc", "speed", "distance", "elapsed", "clock", "gear"])!;
    Check("Video: nur brauchbare GPS-Punkte", tl.Points.Count == 4 && Near(tl.DurationSeconds, 20));
    Check("Video: SoC interpoliert", tl.ValueAt("soc", 17.5) is ("SoC", "77,5 %"), tl.ValueAt("soc", 17.5)?.Value ?? "null");
    Check("Video: Tempo interpoliert", tl.ValueAt("speed", 2.5)?.Value == "25 km/h", tl.ValueAt("speed", 2.5)?.Value ?? "null");
    Check("Video: Fahrzeit", tl.ValueAt("elapsed", 20)?.Value == "0:00:20");
    Check("Video: Strecke steigt", tl.ValueAt("distance", 0)?.Value == "0,0 km" && tl.ValueAt("distance", 20)?.Value == "0,4 km", tl.ValueAt("distance", 20)?.Value ?? "null");
    Check("Video: unbekannter Wert → null", tl.ValueAt("gibtsnicht", 0) is null);
    Check("Video: Werte ohne Daten → Strich", TripTimeline.Create(trip, speedOpt, ["pack_v"])!.ValueAt("pack_v", 5)?.Value == "–");
    int frames = 600, hold = TripTimeline.HoldFrames(frames);
    Check("Video: Anfang und Ende", Near(tl.TimeAt(0, frames), 0) && Near(tl.TimeAt(frames - hold - 1, frames), 20)
                                    && Near(tl.TimeAt(frames - 1, frames), 20) && hold == 45);
    Check("Video: Zeit läuft vorwärts", Enumerable.Range(1, frames - 1).All(i => tl.TimeAt(i, frames) >= tl.TimeAt(i - 1, frames)));
    var endPos = tl.PositionAt(tl.TimeAt(frames - 1, frames));
    Check("Video: Trail endet am Ziel", Near(endPos.X, tl.Points[^1].X, 1e-12) && Near(endPos.Y, tl.Points[^1].Y, 1e-12));
    Check("Video: ohne GPS nicht möglich", TripTimeline.Create([Vs(0, null, null, 80), Vs(5, 48, 11)], speedOpt, []) is null);
    var avail = TripVideoValues.Available(trip);
    Check("Video: Auswahl beginnt mit SoC, Schlüssel eindeutig", avail[0].Key == "soc" && avail.Select(a => a.Key).Distinct().Count() == avail.Count);

    var (wx, wy) = VideoMap.World(0, 0);
    Check("Video: Mercator Mitte", Near(wx, 0.5) && Near(wy, 0.5));
    foreach (var (vw, vh) in new[] { (1920, 1080), (1080, 1920), (1080, 1080) })
    {
        var m = VideoMap.Fit(tl.Points, vw, vh, 60);
        Check($"Video: Track im Bild {vw}x{vh}", tl.Points.Select(p => m.ToPixel(p.X, p.Y))
              .All(p => p.X > 59 && p.X < vw - 59 && p.Y > 59 && p.Y < vh - 59));
        var tiles = m.Tiles();
        Check($"Video: Kacheln decken {vw}x{vh}", tiles.Min(k => k.Left) <= 0 && tiles.Min(k => k.Top) <= 0
              && tiles.Max(k => k.Left + k.Size) >= vw && tiles.Max(k => k.Top + k.Size) >= vh
              && tiles.Count <= 60 && tiles.All(k => k.Size is >= 320 and < 640), $"{tiles.Count} Kacheln, z{tiles[0].Z}");
        foreach (var corner in Enum.GetValues<VideoCorner>())
        {
            var mp = VideoMap.Fit(tl.Points, vw, vh, 60, 400, 300, corner);
            bool l = corner is VideoCorner.TopLeft or VideoCorner.BottomLeft, t = corner is VideoCorner.TopLeft or VideoCorner.TopRight;
            var px = tl.Points.Select(p => mp.ToPixel(p.X, p.Y)).ToList();
            Check($"Video: Einblendung verdeckt nichts {vw}x{vh} {corner}", px.All(p =>
                p.X >= 0 && p.X <= vw && p.Y >= 0 && p.Y <= vh
                && !((l ? p.X < 400 : p.X > vw - 400) && (t ? p.Y < 300 : p.Y > vh - 300))));
        }
    }
    var still = VideoMap.Fit([(0.5, 0.4), (0.5, 0.4)], 1080, 1920, 60);
    Check("Video: Stillstand → endlicher Maßstab", double.IsFinite(still.Scale) && still.Tiles().Count is > 0 and <= 60);
}

Console.WriteLine(failed == 0 ? "\nAlle Tests bestanden." : $"\n{failed} Test(s) fehlgeschlagen.");
return failed == 0 ? 0 : 1;

sealed class FixedLocation : ILocationSource
{
    public GpsFix? Latest { get; set; }
}

/// <summary>Simulierter ELM327 mit e-up/Mii-BMS, angebunden über zwei Streams.</summary>
sealed class FakeElm
{
    private readonly BlockingCollection<byte[]> _toHost = new();
    public Stream ToHost { get; }
    public Stream FromHost { get; }
    private readonly StringBuilder _cmd = new();
    private bool _headers;
    private int _tx = 0x7E5;
    public List<string> Commands { get; } = [];
    /// <summary>Verhält sich wie ein Klon ohne AT FC SH / AT AT.</summary>
    public bool NoFlowControl { get; init; }
    /// <summary>Diese DIDs antworten mit NO DATA.</summary>
    public HashSet<int> NoDataDids { get; } = [];
    /// <summary>Wenn gesetzt: Akku-Strom in A (negativ = Laden), z. B. abhängig von einer Testuhr.</summary>
    public Func<double>? CurrentA { get; set; }
    private int Rx => _tx == 0x765 ? 0x7CF : _tx + 8;

    public FakeElm()
    {
        ToHost = new ReadStream(_toHost);
        FromHost = new WriteStream(OnBytes);
    }

    private void OnBytes(byte[] data)
    {
        foreach (var b in data)
        {
            if (b == '\r') { Handle(_cmd.ToString()); _cmd.Clear(); }
            else _cmd.Append((char)b);
        }
    }

    private void Reply(string s) => _toHost.Add(Encoding.ASCII.GetBytes(s + "\r\r>"));

    private void Handle(string cmd)
    {
        if (cmd == "ATZ") { Reply("\r\rELM327 v1.4b"); return; }
        Commands.Add(cmd);
        if (cmd == "ATH1") _headers = true;
        if (cmd.StartsWith("ATSH")) _tx = Convert.ToInt32(cmd[4..], 16);
        if (NoFlowControl && (cmd.StartsWith("ATFC") || cmd.StartsWith("ATAT"))) { Reply("?"); return; }
        if (cmd.StartsWith("AT")) { Reply("OK"); return; }
        if (!_headers) { Reply("?"); return; }

        if (cmd.StartsWith("01")) { Reply("NO DATA"); return; } // Mode 01 (Fahrpedal) nicht unterstützt
        var did = Convert.ToUInt16(cmd[2..], 16);
        if (NoDataDids.Contains(did)) { Reply("NO DATA"); return; }
        string? data = (_tx, did) switch
        {
            (0x765, 0x1DD0) => "B4",       // 180/2 = 90 %
            (0x7E0, 0xF802) => "01" + Convert.ToHexString(Encoding.ASCII.GetBytes("VSSZZZAAZLD012345")),
            (0x7E0, 0xF40D) => "32",       // 50 km/h
            (0x7E0, 0x147E) => "1388",     // 5000/250 = 20 kW
            (0x7E0, 0x12B0) => "FE0C",     // -500/1000 = -0.5 m/s²
            (0x7E0, 0x14CB) => "01",       // D
            (0x7E0, 0xF446) => "3C",       // 60-40 = 20 °C
            (0x7E5, 0x02BD) => "00" + 12345.ToString("X6"),
            (0x765, _) or (0x7E0, _) => null,
            _ => did switch
        {
            0x028C => "D2",               // 84 %
            0x1E3B => "0591",             // 1425/4 = 356.25 V
            0x1E3D => CurrentA is { } ca ? ((int)Math.Round(2044 - 4 * ca())).ToString("X4") : (2044 + 50).ToString("X4"), // (2094-2044)/4 = 12.5 → -12.5 A (Laden)
            0x2A0B => "04A0",             // 1184/64 = 18.5 °C
            0x1E33 => "4180",
            0x1E34 => "4160",
            >= 0x1E40 and <= 0x1E93 => (0x3E66 + (did - 0x1E40) * 4).ToString("X4"),
            >= 0x1EAE and <= 0x1EBC => "0500",
            0x1E32 => 1_000_000.ToString("X8") + (-1_100_000).ToString("X8") + 2_000_000.ToString("X8") + (-2_200_000).ToString("X8"),
            0x74CB => "2C88" + "0000" + string.Concat(Enumerable.Repeat("E4", 84)), // 11400 → 114 Ah; E4=228 → 95 %
            _ => null
        }
        };
        if (did == 0x1EBD) { Reply("7ED037F2231AAAAAA"); return; }
        if (data is null) { Reply("NO DATA"); return; }

        var payload = Convert.FromHexString($"62{did:X4}{data}");
        if (payload.Length <= 7)
        {
            Reply($"{Rx:X3}{payload.Length:X2}{Convert.ToHexString(payload)}".PadRight(19, 'A'));
            return;
        }
        // Multi-Frame
        var sb = new StringBuilder();
        sb.Append($"{Rx:X3}1{payload.Length >> 8:X1}{payload.Length & 0xFF:X2}{Convert.ToHexString(payload[..6])}\r");
        int seq = 1;
        for (int i = 6; i < payload.Length; i += 7, seq++)
        {
            var chunk = payload[i..Math.Min(i + 7, payload.Length)];
            sb.Append($"{Rx:X3}2{seq & 0xF:X1}{Convert.ToHexString(chunk)}".PadRight(19, 'A') + "\r");
        }
        Reply(sb.ToString().TrimEnd('\r'));
    }

    private sealed class ReadStream(BlockingCollection<byte[]> q) : Stream
    {
        private byte[] _pending = [];
        private int _pos;
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= _pending.Length)
            {
                try { _pending = q.Take(); } catch (InvalidOperationException) { return 0; }
                _pos = 0;
            }
            int n = Math.Min(count, _pending.Length - _pos);
            Array.Copy(_pending, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        protected override void Dispose(bool disposing) { q.CompleteAdding(); base.Dispose(disposing); }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => 0; public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => 0; public override void SetLength(long v) { }
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    private sealed class WriteStream(Action<byte[]> onWrite) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) => onWrite(buffer[offset..(offset + count)]);
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => 0; public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => 0; public override void SetLength(long v) { }
    }
}
