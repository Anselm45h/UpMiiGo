using System.Globalization;
using Android.Bluetooth;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Car.App;
using AndroidX.Car.App.Model;
using AndroidX.Car.App.Validation;
using AndroidX.Lifecycle;
using MiiBmsReader.Core;
using CarAction = AndroidX.Car.App.Model.Action;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>
/// Android-Auto-Einstieg (Car App Library). Android Auto erlaubt nur feste Vorlagen;
/// die App erscheint in der Kategorie "IOT". Eigene Zeichnungen (Diagramme, Karte) sind dort nicht möglich.
/// Ohne Play-Store-Freigabe nur mit Android Auto → Entwicklereinstellungen → "Unbekannte Quellen".
/// Debug-Builds lassen jeden Host zu (Desktop Head Unit), Release-Builds nur die Google-Hosts.
/// </summary>
[Service(Exported = true, Label = "UpMiiGo")]
[IntentFilter(["androidx.car.app.CarAppService"], Categories = ["androidx.car.app.category.IOT"])]
public sealed class UpMiiGoCarAppService : CarAppService
{
    public override HostValidator CreateHostValidator()
    {
#if DEBUG
        // Entwicklung: jeden Host zulassen (Desktop Head Unit zum Testen)
        return HostValidator.AllowAllHostsValidator!;
#else
        // Release: nur die offiziellen Android-Auto-Hosts von Google (Liste aus der Car App Library).
        // AllowAllHostsValidator ist laut Google nur zum Testen gedacht.
        int list = Resources!.GetIdentifier("hosts_allowlist_sample", "array", PackageName);
        if (list == 0) return HostValidator.AllowAllHostsValidator!; // sollte nie passieren
        return new HostValidator.Builder(ApplicationContext!).AddAllowedHosts(list)!.Build()!;
#endif
    }

    public override Session OnCreateSession() => new UpMiiGoCarSession();
}

internal sealed class UpMiiGoCarSession : Session
{
    public override Screen OnCreateScreen(Intent? intent)
    {
        AppLanguage.Apply(CarContext!);
        // Große SOC-Anzeige braucht das Bild im PaneTemplate (Car-API 4); ältere Hosts bekommen die Liste
        return CarContext!.CarAppApiLevel >= 4 ? new SocCarScreen(CarContext!) : new BatteryCarScreen(CarContext!);
    }
}

/// <summary>
/// Startbildschirm im Auto: Ladestand groß als Ring mit Prozentzahl (Bild im PaneTemplate),
/// darunter Leistung und Temperatur. "Details" öffnet die Liste mit allen Werten.
/// Android Auto zählt eine Pane-Aktualisierung nur dann nicht als neuen Schritt (max. 5 je Aufgabe),
/// wenn Titel und Zeilentexte gleich bleiben. Deshalb stehen alle Live-Werte und der Zustand im Bild;
/// der Zeilentext ändert sich nur beim Verbinden, Trennen oder bei einem Verbindungsfehler.
/// </summary>
internal sealed class SocCarScreen(CarContext ctx) : LiveCarScreen(ctx)
{
    public override ITemplate OnGetTemplate()
    {
        var s = AppSession.Snapshot;
        bool connected = AppSession.Elm is not null;

        double? soc = connected ? CarSoc.Value(s) : null;
        string sub, info = "";
        bool warn = false;
        if (!connected) sub = CarLink.Busy ? T("Verbinde …") : T("nicht verbunden");
        else if (CarLink.ReadError) { sub = T("Lesefehler"); warn = true; info = CarSoc.InfoLine(s); }
        else
        {
            sub = s.SocAbsolute is double a && s.SocDisplay is not null ? Tf("absolut {0} %", a.ToString("0.0", De)) : "";
            info = CarSoc.InfoLine(s);
        }
        var bmp = CarSocGauge.Render(soc, sub, info, warn, Ctx.IsDarkMode);

        var pane = new Pane.Builder()
            .SetImage(new CarIcon.Builder(AndroidX.Core.Graphics.Drawable.IconCompat.CreateWithBitmap(bmp)!).Build()!)!
            // Zeilentext nur bei Verbinden/Trennen/Fehler ändern (siehe oben); Ladezustand-Vorlage vermeiden
            .AddRow(Row(T("Ladestand wie im Kombiinstrument"),
                connected ? T("Alle Werte unter „Details“")
                          : CarLink.Busy ? T("Verbinde …") : (CarLink.Message ?? T("Tippe auf „Verbinden“."))))!;

        var strip = new ActionStrip.Builder()
            .AddAction(ConnectAction(connected))!
            .AddAction(new CarAction.Builder()
                .SetTitle(T("Details"))!
                .SetOnClickListener(new Click(() => ScreenManager!.Push(new BatteryCarScreen(Ctx))))!
                .Build()!)!
            .Build()!;

#pragma warning disable CS0618
        return new PaneTemplate.Builder(pane.Build()!)
            .SetTitle(T("UpMiiGo – Ladestand"))!
            .SetHeaderAction(CarAction.AppIcon!)!
            .SetActionStrip(strip)!
            .Build()!;
#pragma warning restore CS0618
    }
}

/// <summary>
/// Akku-Details im Auto: wichtigste Werte als Liste, Aktion Verbinden/Trennen.
/// Ist das Auto verbunden, werden die Werte alle 2 s gelesen, solange der Bildschirm sichtbar ist.
/// </summary>
internal sealed class BatteryCarScreen(CarContext ctx) : LiveCarScreen(ctx)
{
    public override ITemplate OnGetTemplate()
    {
        var s = AppSession.Snapshot;
        bool connected = AppSession.Elm is not null;

        var list = new ItemList.Builder();
        if (!connected)
        {
            list.SetNoItemsMessage(CarLink.Message ?? T("Nicht verbunden. Tippe auf „Verbinden“."));
        }
        else
        {
            list.AddItem(Row(T("Ladestand"),
                Tf("{0} % Anzeige · {1} % absolut", N(s.SocDisplay, "0"), N(s.SocAbsolute, "0.0"))));
            list.AddItem(Row(T("Leistung"),
                Tf("{0} kW · {1} V · {2} A", N(s.PowerKw, "0.0"), N(s.PackVoltage, "0"), N(s.PackCurrent, "0.0"))));
            list.AddItem(Row(T("Zellen"),
                Tf("min {0} V · max {1} V · Δ {2} mV", N(s.CellVoltageMin, "0.000"), N(s.CellVoltageMax, "0.000"), N(s.CellVoltageDelta * 1000, "0"))));
            list.AddItem(Row(T("Akkutemperatur"), $"{N(s.PackTemp, "0.0")} °C"));
            list.AddItem(Row(T("SOH (Schätzung)"), SohText()));
            var rec = AppSession.IsRecording && AppSession.CurrentRecording is { } m
                ? Tf("Aufzeichnung läuft · {0} km · {1} Punkte", m.EffectiveDistanceKm.ToString("0.0", De), m.SampleCount)
                : (CarLink.Message ?? T("Live-Werte alle 2 s"));
            list.AddItem(Row(T("Status"), rec));
        }

        var strip = new ActionStrip.Builder()
            .AddAction(ConnectAction(connected))!
            .Build()!;

        // Header-API erst ab Car-API 7; die älteren Methoden laufen auf allen Android-Auto-Versionen
#pragma warning disable CS0618
        return new ListTemplate.Builder()
            .SetTitle(T("UpMiiGo – Akku"))!
            .SetHeaderAction(ScreenManager!.StackSize > 1 ? CarAction.Back! : CarAction.AppIcon!)!
            .SetActionStrip(strip)!
            .SetLoading(CarLink.Busy && !connected)!
            .Let(b => CarLink.Busy && !connected ? b : b.SetSingleList(list.Build()!)!)
            .Build()!;
#pragma warning restore CS0618
    }

    private string SohText()
    {
        try
        {
            var r = SohCalculator.Compute(AppSession.Soh(Ctx).Load(), AppSession.SohMinDeltaSoc);
            if (r.SohPercent is not null) return SohCalculator.Format(r);
            return r.BmsSohPercent is { } b ? Tf("BMS meldet {0} %", b.ToString("0", De)) : T("noch keine Daten");
        }
        catch (Exception)
        {
            return "–";
        }
    }
}

/// <summary>
/// Gemeinsame Basis der Auto-Bildschirme: neu zeichnen bei neuen Werten, Live-Lesen solange
/// ein Bildschirm sichtbar ist, Aktion Verbinden/Trennen.
/// </summary>
internal abstract class LiveCarScreen : Screen
{
    protected static CultureInfo De => MiiBmsReader.Core.Loc.Culture;

    private readonly Handler _main = new(Looper.MainLooper!);
    private bool _visible;

    protected LiveCarScreen(CarContext ctx) : base(ctx)
    {
        Lifecycle!.AddObserver(new LifecycleWatcher(OnLifecycle));
        AppSession.ConnectionChanged += Refresh;
        AppSession.RecordingStateChanged += Refresh;
        CarLink.Changed += Refresh;
    }

    private void OnLifecycle(Lifecycle.Event e)
    {
        if (e == Lifecycle.Event.OnStart && !_visible) { _visible = true; CarLink.Acquire(); }
        else if (e == Lifecycle.Event.OnStop && _visible) { _visible = false; CarLink.Release(); }
        else if (e == Lifecycle.Event.OnDestroy)
        {
            if (_visible) { _visible = false; CarLink.Release(); }
            AppSession.ConnectionChanged -= Refresh;
            AppSession.RecordingStateChanged -= Refresh;
            CarLink.Changed -= Refresh;
        }
    }

    protected CarContext Ctx => CarContext!;

    private void Refresh() => _main.Post(Invalidate);

    protected CarAction ConnectAction(bool connected) => new CarAction.Builder()
        .SetTitle(connected ? T("Trennen") : T("Verbinden"))!
        .SetOnClickListener(new Click(() => _ = CarLink.ToggleConnectionAsync(Ctx)))!
        .Build()!;

    protected static Row Row(string title, string text) =>
        new Row.Builder().SetTitle(title)!.AddText(text)!.Build()!;

    protected static string N(double? v, string f) => v?.ToString(f, De) ?? "–";

    protected sealed class Click(System.Action onClick) : Java.Lang.Object, IOnClickListener
    {
        public void OnClick() => onClick();
    }

    private sealed class LifecycleWatcher(Action<Lifecycle.Event> onEvent) : Java.Lang.Object, ILifecycleEventObserver
    {
        public void OnStateChanged(ILifecycleOwner source, Lifecycle.Event e) => onEvent(e);
    }
}

/// <summary>
/// Verbindung und Live-Lesen im Auto, gemeinsam für alle Auto-Bildschirme. Gelesen wird alle 2 s,
/// solange mindestens ein Auto-Bildschirm sichtbar ist (Zähler, weil beim Wechsel zwischen
/// Bildschirmen Start und Stop in beliebiger Reihenfolge kommen können).
/// </summary>
internal static class CarLink
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly object Gate = new();
    private static int _visible;
    private static CancellationTokenSource? _loop;

    /// <summary>Neue Werte oder neuer Zustand (aus beliebigem Thread).</summary>
    public static event System.Action? Changed;

    public static bool Busy { get; private set; }
    /// <summary>Hinweis für den Nutzer (Verbinden, Fehler); null, wenn alles läuft.</summary>
    public static string? Message { get; private set; }
    /// <summary>"Verbunden mit …" nach erfolgreichem Verbinden im Auto.</summary>
    public static string? ConnectedText { get; private set; }
    /// <summary>Letzter Lesevorgang ist fehlgeschlagen.</summary>
    public static bool ReadError { get; private set; }

    private static void Notify() => Changed?.Invoke();

    public static void Acquire()
    {
        lock (Gate) _visible++;
        StartLoop();
    }

    public static void Release()
    {
        bool stop;
        lock (Gate) { _visible = Math.Max(0, _visible - 1); stop = _visible == 0; }
        if (stop) StopLoop();
    }

    // ---------------------------------------------------------------- Verbinden

    public static async Task ToggleConnectionAsync(CarContext ctx)
    {
        if (Busy) return;
        if (AppSession.Elm is { } elm)
        {
            if (AppSession.IsRecording)
            {
                await AppSession.StopRecordingAsync();
                RecordingService.Stop(ctx);
            }
            StopLoop();
            await AppSession.CaptureSohPointAsync(ctx, T("Trennen"));
            AppSession.SetConnection(null);
            try { await elm.DisposeAsync(); } catch { }
            Message = T("Getrennt.");
            ConnectedText = null;
            ReadError = false;
            Notify();
            return;
        }

        Busy = true;
        Message = T("Verbinde …");
        Notify();
        try
        {
            string result = await ConnectAsync(ctx);
            if (AppSession.Elm is not null) { ConnectedText = result; Message = null; }
            else Message = result;
        }
        catch (Exception ex)
        {
            Message = T("Fehler: ") + ex.Message;
        }
        finally
        {
            Busy = false;
            Notify();
        }
        if (AppSession.Elm is not null) StartLoop();
    }

    private static async Task<string> ConnectAsync(CarContext ctx)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(31)
            && ctx.CheckSelfPermission(Android.Manifest.Permission.BluetoothConnect) != Permission.Granted)
            return T("Bluetooth-Berechtigung fehlt. Bitte die App einmal am Handy öffnen.");

        var adapter = ((BluetoothManager?)ctx.GetSystemService(Context.BluetoothService))?.Adapter;
        if (adapter is null || !adapter.IsEnabled) return T("Bluetooth ist aus.");

        AppSession.LoadSettings(ctx);
        var device = AdapterConnector.Stored(adapter, AppSession.AdapterKind);
        if (device is null)
        {
            var obd = AdapterConnector.BondedClassic(adapter).Where(c => c.LooksLikeObd).ToList();
            device = obd.Count == 1 ? obd[0] : null;
        }
        if (device is null) return T("Kein Adapter gespeichert. Bitte einmal am Handy verbinden.");

        // Hintergrundprüfung (SOH) belegt den Adapter evtl. gerade kurz
        for (int i = 0; i < 60 && AppSession.SohJobBusy; i++) await Task.Delay(500);

        var transport = await AdapterConnector.ConnectAsync(ctx, device);
        var elm = new Elm327Client(transport);
        try
        {
            await elm.InitializeAsync();
        }
        catch
        {
            await elm.DisposeAsync();
            throw;
        }
        AppSession.SetConnection(elm);
        try { await AppSession.Reader!.ReadVehicleInfoAsync(AppSession.Snapshot); } catch (Exception) { }
        await AppSession.CaptureSohPointAsync(ctx, T("Verbinden"));
        return Tf("Verbunden mit {0}", device.Name);
    }

    // ---------------------------------------------------------------- Live-Werte

    private static void StartLoop()
    {
        CancellationTokenSource cts;
        lock (Gate)
        {
            if (_loop is not null || _visible == 0 || AppSession.Elm is null) return;
            cts = new CancellationTokenSource();
            _loop = cts;
        }
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested && AppSession.Reader is { } reader)
            {
                try
                {
                    // Während einer Aufzeichnung liest der Aufzeichnungsdienst ohnehin mit
                    if (AppSession.IsIMiev && AppSession.Elm is { } ie)
                        await new IMievReader(ie).ReadAsync(AppSession.Snapshot, cells: false, cts.Token);
                    else if (!AppSession.IsRecording) await reader.ReadSummaryAsync(AppSession.Snapshot, cts.Token);
                    Message = null;
                    ReadError = false;
                }
                catch (System.OperationCanceledException) { break; }
                catch (Exception ex) when (ex is ObdException or TimeoutException)
                {
                    Message = T("Lesefehler: ") + ex.Message;
                    ReadError = true;
                }
                Notify();
                try { await Task.Delay(Interval, cts.Token); } catch (System.OperationCanceledException) { break; }
            }
            lock (Gate) if (_loop == cts) _loop = null;
        });
    }

    private static void StopLoop()
    {
        lock (Gate)
        {
            _loop?.Cancel();
            _loop = null;
        }
    }
}

internal static class BuilderExtensions
{
    public static T Let<T>(this T value, Func<T, T> f) => f(value);
}
