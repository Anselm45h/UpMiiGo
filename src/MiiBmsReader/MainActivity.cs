using System.Text;
using Android.Bluetooth;
using Android.Content.PM;
using Android.Content.Res;
using Android.Graphics;
using Android.Text;
using Android.Text.Style;
using Android.Util;
using Android.Views;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

[Activity(Label = "UpMiiGo", MainLauncher = true,
          Theme = "@style/AppTheme.Starting", // Logo statt weißem Bildschirm beim Start
          LaunchMode = LaunchMode.SingleTop,
          ScreenOrientation = ScreenOrientation.Portrait)]
public partial class MainActivity : Activity
{
    private const int PermissionRequestCode = 42;

    // Verbindung und Messwerte liegen in AppSession, damit der Aufzeichnungsdienst sie mitnutzen kann
    private static Elm327Client? _elm => AppSession.Elm;
    private static BmsReader? _reader => AppSession.Reader;
    private static BmsSnapshot _snapshot => AppSession.Snapshot;
    private CancellationTokenSource? _liveCts;
    private bool _busy;
    /// <summary>„Zellen auslesen“ läuft (geht auch während des Live-Modus).</summary>
    private bool _cellsBusy;

    // Kopf
    private LinearLayout _appBar = null!;
    private TextView _status = null!;
    private TextView _vehicle = null!;
    private ProgressBar _progress = null!;
    private Button _btnConnect = null!, _btnAll = null!, _btnLive = null!, _btnSend = null!, _btnCells = null!;

    // Seiten
    private enum Page { Overview, Trips, TripDetail, Charge, Sprint, Soh, Log, Settings }
    private readonly Dictionary<Page, View> _pages = [];
    private readonly Dictionary<Page, TextView> _tabs = [];
    private HorizontalScrollView _tabScroll = null!;
    private ScrollView _scroll = null!;

    // Übersicht
    private TileView _tSoc = null!, _tPower = null!, _tVoltage = null!, _tCurrent = null!, _tTemp = null!,
                     _tDelta = null!, _tCellMax = null!, _tCellMin = null!, _tCapacity = null!, _tSoh = null!,
                     _tCharged = null!, _tDischarged = null!, _t12V = null!;

    // Zellen
    private CellBarView _bars = null!;
    private TextView _cellsTime = null!, _moduleTable = null!, _cellSoh = null!;
    private LinearLayout _tempGrid = null!;
    private readonly TileView[] _tempTiles = new TileView[MiiBmsDids.TempSensorCount];

    // Log
    private TextView _log = null!;
    private EditText _manual = null!;
    private readonly Queue<string> _logLines = new();

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        UiTheme.Init(this); // Hell/Dunkel + Akzentfarbe aus den Einstellungen
        AppLanguage.Apply(this); // Sprache vor dem Aufbau der Oberfläche festlegen
        // Start-Theme (Logo) durch das normale Theme ersetzen – dunkel, damit auch Systemelemente
        // (Auswahllisten, Dialoge, Eingabefelder) zum dunklen Design passen
        SetTheme(UiTheme.IsDark ? Resource.Style.AppTheme_Dark : Resource.Style.AppTheme);
        base.OnCreate(savedInstanceState);
        if (!OperatingSystem.IsAndroidVersionAtLeast(35)) // ab Android 15 randlos, Farbe kommt von der App-Leiste
        {
            Window?.SetStatusBarColor(UiTheme.PrimaryDark);
            Window?.SetNavigationBarColor(UiTheme.Background);
        }
        AppSession.LoadSettings(this);
        AppSession.AdoptBackgroundConnection(); // z. B. Ladelog aus dem Hintergrund läuft schon
        ApplyKeepScreenOn();
        SohCapture.Apply(this);
        SetContentView(BuildUi());
        ApplyExpertMode();
        ShowPage(Page.Overview);
        RenderSnapshot();

        AppSession.ConnectionChanged += OnSessionChanged;
        AppSession.Reconnected += OnReconnected;
        AppSession.RecordingStateChanged += OnSessionChanged;
        AppSession.SampleRecorded += OnSampleRecorded;
        AppSession.RecordingFinished += OnRecordingFinished;
        if (_elm is not null) SetStatus(Tf("Verbunden · {0}", _elm.AdapterInfo));
        _scroll.PostDelayed(MaybeAskShare, 800); // anonymer SOH-Vergleich: einmalige Frage
        _scroll.PostDelayed(MaybeShowWhatsNew, 1000); // nach einem Update: neue Funktionen
#if !PLAYSTORE // Play-Version bekommt Updates nur über Google Play
        _scroll.PostDelayed(MaybeCheckUpdate, 2500); // neue App-Version auf upmiigo.de? (bei jedem Start)
#endif
        if (AppSession.AutoMode && !_autoConnectSuppressed) AppSession.StartAutoConnect();
        if (AnyBackgroundOption) _scroll.PostDelayed(() => AfterWhatsNew(EnsureBackgroundAllowed), 1500); // höchstens einmal pro App-Start
    }

    /// <summary>
    /// Nach bewusstem Trennen verbindet der Automatik-Modus nicht von selbst wieder (bis zum Neustart der App
    /// oder bis von Hand verbunden wird).
    /// </summary>
    private static bool _autoConnectSuppressed;

    private void OnReconnected(Elm327Client elm)
    {
        elm.Log += AppendLog;
        SetStatus(Tf("Wieder verbunden · {0}", elm.AdapterInfo));
        RunOnUiThread(() => _ = AfterConnectedAsync());
    }

    /// <summary>
    /// Wollte der Nutzer den Live-Modus (eingeschaltet und nicht selbst beendet)? Bleibt bei einem
    /// Verbindungsabriss gesetzt, damit Live nach dem Neuverbinden automatisch weiterläuft.
    /// </summary>
    private bool _liveWanted;

    /// <summary>
    /// Nach jeder erfolgreichen Verbindung (von Hand oder automatisch): einmal alle Daten lesen und
    /// einen vorher laufenden Live-Modus wieder starten. Läuft auf dem UI-Thread.
    /// </summary>
    private async Task AfterConnectedAsync()
    {
        try
        {
            // Sprint-Messung braucht den Adapter exklusiv
            if (_elm is null || _sprintCts is not null) return;
            for (int i = 0; i < 40 && _busy; i++) await Task.Delay(250); // laufende Aktion abwarten
            if (_elm is null || _busy) return;
            await ReadAllAsync();
            if (_elm is not null && _liveWanted && _liveCts is null && !AppSession.IsRecording && !_busy)
                ToggleLive();
        }
        catch (Exception ex)
        {
            SetStatus(T("Fehler: ") + ex.Message);
        }
    }

    private void OnSessionChanged() => RunOnUiThread(() =>
    {
        if (_elm is null && _liveCts is not null) _liveCts.Cancel(); // Verbindung weg → Live beenden
        if (_elm is null && AppSession.Reconnecting)
            _status.Text = AppSession.LinkLostUtc is null
                ? T("Automatik-Modus – verbinde mit dem gespeicherten Adapter …")
                : T("Verbindung verloren – verbinde automatisch neu …");
        UpdateButtons();
        RenderLinkBar();
        if (_currentPage == Page.Charge) RenderChargeStatus();
        RenderRecordingControls();
        if (!AppSession.IsRecording) RefreshTripList();
        if (_elm is null && _sprintCts is not null) StopSprint();
        RenderSprintControls();
    });

    private void OnSampleRecorded(RecordSample s, RecordingMeta m) => RunOnUiThread(() =>
    {
        RenderSnapshot();
        RenderRecordingControls();
    });

    // ================================================================ UI-Aufbau

    private View BuildUi()
    {
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetBackgroundColor(UiTheme.Background);

        root.AddView(BuildAppBar());

        _progress = new ProgressBar(this, null, Android.Resource.Attribute.ProgressBarStyleHorizontal)
        {
            Max = MiiBmsDids.CellCount,
            Visibility = ViewStates.Invisible,
            ProgressTintList = ColorStateList.ValueOf(UiTheme.Primary),
            ProgressBackgroundTintList = ColorStateList.ValueOf(UiTheme.PrimarySoft),
        };
        root.AddView(_progress, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(4)));
        root.AddView(BuildLinkBar()); // Verbindungszustand, immer sichtbar

        root.AddView(BuildTabs());
        _actionRow = BuildActionRow(); // „Alles lesen“ / „Live“ – nur im Reiter „Übersicht“ sichtbar
        root.AddView(_actionRow);

        _pages[Page.Overview] = BuildOverviewPage();
        _pages[Page.Trips] = BuildTripsPage();
        _pages[Page.TripDetail] = BuildTripDetailPage();
        _pages[Page.Charge] = BuildChargePage();
        _pages[Page.Sprint] = BuildSprintPage();
        _pages[Page.Soh] = BuildSohPage();
        _pages[Page.Log] = BuildLogPage();
        _pages[Page.Settings] = BuildSettingsPage();

        var pageHost = new FrameLayout(this);
        foreach (var p in _pages.Values) pageHost.AddView(p);
        int pad = Dp(12);
        pageHost.SetPadding(pad, 0, pad, Dp(24));

        _scroll = new ScrollView(this) { FillViewport = true };
        _scroll.AddView(pageHost);
        root.AddView(_scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));

        // Ab Android 15 zeichnet die App randlos – Statusleiste/Navigationsleiste freihalten
        if (OperatingSystem.IsAndroidVersionAtLeast(35))
        {
            int appBarTop = _appBar.PaddingTop;
            root.SetOnApplyWindowInsetsListener(new InsetsListener((v, insets) =>
            {
                if (!OperatingSystem.IsAndroidVersionAtLeast(30)) return;
                var bars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.Ime());
                _appBar.SetPadding(_appBar.PaddingLeft, appBarTop + bars.Top, _appBar.PaddingRight, _appBar.PaddingBottom);
                v.SetPadding(0, 0, 0, bars.Bottom);
            }));
        }

        UpdateButtons();
        StartLinkTicker();
        return root;
    }

    private View BuildAppBar()
    {
        _appBar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _appBar.SetBackgroundColor(UiTheme.AppBar);
        _appBar.SetPadding(Dp(16), Dp(14), Dp(12), Dp(14));
        _appBar.SetGravity(GravityFlags.CenterVertical);

        var texts = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _appBar.AddView(texts, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));

        var title = UiTheme.Text(this, 22, Color.White, bold: true);
        title.Text = "UpMiiGo";
        texts.AddView(title);

        _status = UiTheme.Text(this, 13, Color.Argb(220, 255, 255, 255));
        _status.Text = T("Nicht verbunden");
        _status.SetMaxLines(2);
        texts.AddView(_status);

        _vehicle = UiTheme.Text(this, 13, Color.Argb(220, 255, 255, 255));
        _vehicle.Typeface = Typeface.Create("sans-serif", TypefaceStyle.Normal);
        _vehicle.SetTextIsSelectable(true);
        _vehicle.Visibility = ViewStates.Gone;
        texts.AddView(_vehicle);

        // Verbinden/Trennen oben rechts in der blauen Leiste
        _btnConnect = UiTheme.StyledButton(this, T("Verbinden"), UiTheme.ButtonStyle.Filled);
        _btnConnect.Background = UiTheme.Pressable(this, Color.White, 20);
        _btnConnect.SetTextColor(UiTheme.AppBar);
        _btnConnect.SetTextSize(Android.Util.ComplexUnitType.Sp, 14);
        _btnConnect.SetPadding(Dp(16), 0, Dp(16), 0);
        _btnConnect.Click += (_, _) => _ = ConnectAsync();
        _appBar.AddView(_btnConnect, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(40))
        {
            LeftMargin = Dp(8)
        });
        return _appBar;
    }

    private View _actionRow = null!;

    private View BuildActionRow()
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetPadding(Dp(12), 0, Dp(12), Dp(4));

        _btnAll = UiTheme.StyledButton(this, T("Alles lesen"), UiTheme.ButtonStyle.Outlined);
        _btnLive = UiTheme.StyledButton(this, T("Live ▶"), UiTheme.ButtonStyle.Outlined);
        _btnAll.Click += (_, _) => _ = ReadAllAsync();
        _btnLive.Click += (_, _) => ToggleLive();

        foreach (var (b, i) in new[] { (_btnAll, 0), (_btnLive, 1) })
        {
            var lp = new LinearLayout.LayoutParams(0, Dp(44), 1);
            if (i > 0) lp.LeftMargin = Dp(8);
            row.AddView(b, lp);
        }
        return row;
    }

    private View BuildTabs()
    {
        var bar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        bar.SetPadding(Dp(12), Dp(8), Dp(12), Dp(8));

        var holder = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        holder.Background = UiTheme.Rounded(this, UiTheme.PrimarySoft, 22);
        holder.SetPadding(Dp(4), Dp(4), Dp(4), Dp(4));

        foreach (var (page, label) in new[] { (Page.Overview, T("Übersicht")), (Page.Trips, T("Fahrten")), (Page.Charge, T("Ladekurve")), (Page.Sprint, "0–100"), (Page.Soh, "SOH"), (Page.Log, T("Log")), (Page.Settings, T("Einstellungen")) })
        {
            var tab = UiTheme.Text(this, 14, UiTheme.Primary, bold: true);
            tab.Text = label;
            tab.Gravity = GravityFlags.Center;
            tab.SetPadding(Dp(14), Dp(8), Dp(14), Dp(8));
            tab.SetMaxLines(1);
            tab.Click += (_, _) => ShowPage(page);
            _tabs[page] = tab;
            // Volle Textbreite; passt alles auf den Bildschirm, wird der Rest gleichmäßig verteilt
            holder.AddView(tab, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, 1));
        }
        // Zu viele Reiter für die Breite → seitlich wischen
        _tabScroll = new HorizontalScrollView(this) { FillViewport = true, HorizontalScrollBarEnabled = false };
        _tabScroll.AddView(holder, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
        bar.AddView(_tabScroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        return bar;
    }

    private void ShowPage(Page page)
    {
        foreach (var (p, view) in _pages)
            view.Visibility = p == page ? ViewStates.Visible : ViewStates.Gone;
        var tabPage = page == Page.TripDetail ? Page.Trips : page;
        foreach (var (p, tab) in _tabs)
        {
            bool sel = p == tabPage;
            tab.Background = sel ? UiTheme.Rounded(this, UiTheme.Primary, 18) : null;
            tab.SetTextColor(sel ? UiTheme.OnPrimary : UiTheme.Primary);
            if (sel) _tabScroll.Post(() => _tabScroll.SmoothScrollTo(
                Math.Max(0, tab.Left - (_tabScroll.Width - tab.Width) / 2), 0)); // gewählten Reiter in die Mitte
        }
        _actionRow.Visibility = page == Page.Overview ? ViewStates.Visible : ViewStates.Gone;
        _scroll.ScrollTo(0, 0);
        _currentPage = page;
        UpdateBackHandling();
        if (page == Page.Trips) RefreshTripList();
        OnPageShown(page);
    }

    private Page _currentPage = Page.Overview;

    // ---------------------------------------------------------------- Seite: Übersicht

    private View BuildOverviewPage()
    {
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };

        page.AddView(UiTheme.SectionTitle(this, T("Batterie")));
        _tSoc = new TileView(this, "SoC", "%", 30);
        _tPower = new TileView(this, T("Leistung"), "kW", 30);
        page.AddView(TileRow(_tSoc, _tPower));
        _tVoltage = new TileView(this, T("Spannung"), "V");
        _tCurrent = new TileView(this, T("Strom"), "A");
        page.AddView(TileRow(_tVoltage, _tCurrent));
        _tTemp = new TileView(this, T("Batterietemperatur"), "°C");
        _t12V = new TileView(this, T("12-V-Bordnetz"), "V");
        page.AddView(TileRow(_tTemp, _t12V));

        page.AddView(UiTheme.SectionTitle(this, T("Zellen")));
        _tCellMax = new TileView(this, T("Zelle max"), "V");
        _tCellMax.SetAccent(UiTheme.MaxMark);
        _tCellMin = new TileView(this, T("Zelle min"), "V");
        _tCellMin.SetAccent(UiTheme.MinMark);
        page.AddView(TileRow(_tCellMax, _tCellMin));
        _tDelta = new TileView(this, T("Zell-Differenz"), "mV", 30);
        page.AddView(TileRow(_tDelta));
        AddCellsSection(page);

        page.AddView(UiTheme.SectionTitle(this, T("Zustand")));
        _tCapacity = new TileView(this, T("Kapazität"), "Ah");
        _tSoh = new TileView(this, "SoH", "%");
        page.AddView(TileRow(_tCapacity, _tSoh));
        _tCharged = new TileView(this, T("Geladen gesamt"), "kWh", 22);
        _tDischarged = new TileView(this, T("Entladen gesamt"), "kWh", 22);
        page.AddView(TileRow(_tCharged, _tDischarged));

        AddFunFactsSection(page);
        return page;
    }

    /// <summary>Kacheln gleichmäßig nebeneinander.</summary>
    private LinearLayout TileRow(params View[] tiles)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        for (int i = 0; i < tiles.Length; i++)
        {
            var lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1);
            if (i > 0) lp.LeftMargin = Dp(10);
            row.AddView(tiles[i], lp);
        }
        var rowLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Dp(10)
        };
        row.LayoutParameters = rowLp;
        return row;
    }

    // ---------------------------------------------------------------- Übersicht: Zellbereich

    /// <summary>Zelldiagramm, Modultabelle und Temperatursensoren – unter „Zellen“ in der Übersicht.</summary>
    private void AddCellsSection(LinearLayout page)
    {
        _btnCells = UiTheme.StyledButton(this, T("Zellen auslesen"), UiTheme.ButtonStyle.Outlined);
        _btnCells.Click += (_, _) => _ = ReadCellsAsync();
        page.AddView(_btnCells, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(44))
        {
            BottomMargin = Dp(10)
        });

        var chartCard = UiTheme.Card(this);
        _cellsTime = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        chartCard.AddView(_cellsTime);
        _bars = new CellBarView(this);
        chartCard.AddView(_bars);
        _cellLegend = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        _cellLegend.Text = T("X-Achse: Modul 1–14 (je 6 Zellen)");
        _cellLegend.Gravity = GravityFlags.Center;
        chartCard.AddView(_cellLegend);
        page.AddView(chartCard);

        page.AddView(UiTheme.SectionTitle(this, T("Module")));
        var tableCard = UiTheme.Card(this);
        _moduleTable = UiTheme.Text(this, 12, UiTheme.TextPrimary);
        _moduleTable.Typeface = Typeface.Monospace;
        _moduleTable.SetTextIsSelectable(true);
        tableCard.AddView(_moduleTable);
        _cellSoh = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        _cellSoh.SetPadding(0, Dp(8), 0, 0);
        tableCard.AddView(_cellSoh);
        page.AddView(tableCard);

        page.AddView(UiTheme.SectionTitle(this, T("Temperatursensoren")));
        _tempGrid = new LinearLayout(this) { Orientation = Orientation.Vertical };
        const int perRow = 4;
        for (int r = 0; r < MiiBmsDids.TempSensorCount / perRow; r++)
        {
            var tiles = new View[perRow];
            for (int c = 0; c < perRow; c++)
            {
                int idx = r * perRow + c;
                tiles[c] = _tempTiles[idx] = new TileView(this, $"T{idx + 1}", "°C", 17);
            }
            _tempGrid.AddView(TileRow(tiles));
        }
        page.AddView(_tempGrid);
        page.AddView(BuildIMievTempView());
    }

    // ---------------------------------------------------------------- Seite: Log

    /// <summary>Reiter „Log“ nur im Expertenmodus anzeigen.</summary>
    private void ApplyExpertMode()
    {
        if (_tabs.TryGetValue(Page.Log, out var tab))
            tab.Visibility = AppSession.ExpertMode ? ViewStates.Visible : ViewStates.Gone;
        if (!AppSession.ExpertMode && _currentPage == Page.Log) ShowPage(Page.Overview);
        // i-MiEV: Funktionen, die per UDS abfragen, ausblenden
        foreach (var p in new[] { Page.Trips, Page.Charge, Page.Sprint, Page.Soh })
            if (_tabs.TryGetValue(p, out var t))
                t.Visibility = AppSession.IsIMiev ? ViewStates.Gone : ViewStates.Visible;
        if (AppSession.IsIMiev && _currentPage is Page.Trips or Page.TripDetail or Page.Charge or Page.Sprint or Page.Soh)
            ShowPage(Page.Overview);
    }

    private View BuildLogPage()
    {
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };

        // Warnhinweis (Expertenbereich)
        var warn = UiTheme.Card(this);
        warn.Background = UiTheme.Rounded(this, UiTheme.WarnSoft, 14, UiTheme.Warn);
        var warnTitle = UiTheme.Text(this, 15, UiTheme.Warn, bold: true);
        warnTitle.Text = T("⚠ Expertenbereich");
        warn.AddView(warnTitle);
        var warnText = UiTheme.Text(this, 13, UiTheme.TextPrimary);
        warnText.SetLineSpacing(0, 1.15f);
        warnText.Text =
            T("Diese Seite zeigt die Rohkommunikation mit dem OBD-Adapter und erlaubt eigene Befehle. " +
            "Sie ist für Fehlersuche durch Fachleute gedacht.\n\n" +
            "• Freigegeben sind nur Lesebefehle (22xxxx) und AT-Befehle – Steuergeräte werden nicht verändert.\n" +
            "• AT-Befehle verstellen aber den Adapter (z. B. Protokoll, Header). Danach können Messwerte falsch sein " +
            "oder ausbleiben – im Zweifel trennen und neu verbinden.\n" +
            "• Befehle nur im Stand senden, nicht während der Fahrt bedienen.\n" +
            "• Das Protokoll kann die Fahrzeug-Identnummer (VIN) enthalten – vor dem Weitergeben prüfen.");
        warn.AddView(warnText, TopMargin(4));
        page.AddView(warn, TopMargin(8));

        page.AddView(UiTheme.SectionTitle(this, T("Befehl senden")));
        var card = UiTheme.Card(this);
        var hint = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        hint.Text = T("Nur AT-Befehle und Lesen (22xxxx) sind erlaubt.");
        card.AddView(hint);

        var manualRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        manualRow.SetGravity(GravityFlags.CenterVertical);
        _manual = new EditText(this) { Hint = T("z. B. 22028C oder ATRV") };
        _manual.SetSingleLine(true);
        _manual.SetTextColor(UiTheme.TextPrimary);
        _manual.BackgroundTintList = ColorStateList.ValueOf(UiTheme.Primary);
        _btnSend = UiTheme.StyledButton(this, T("Senden"), UiTheme.ButtonStyle.Filled);
        _btnSend.Click += (_, _) => _ = SendManualAsync();
        manualRow.AddView(_manual, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        manualRow.AddView(_btnSend, new LinearLayout.LayoutParams(Dp(100), Dp(44)) { LeftMargin = Dp(8) });
        card.AddView(manualRow);
        page.AddView(card);

        page.AddView(UiTheme.SectionTitle(this, T("Kommunikation")));
        var logCard = UiTheme.Card(this);
        _log = UiTheme.Text(this, 10, UiTheme.TextSecondary);
        _log.Typeface = Typeface.Monospace;
        _log.SetTextIsSelectable(true);
        _log.Text = T("Noch keine Kommunikation.");
        logCard.AddView(_log);
        page.AddView(logCard);

        return page;
    }

    private int Dp(float dp) => UiTheme.Dp(this, dp);

    // ================================================================ UI-Aktualisierung

    private void UpdateButtons()
    {
        bool connected = _elm is not null;
        bool live = _liveCts is not null;
        bool rec = AppSession.IsRecording; // Aufzeichnung belegt den Adapter
        _btnConnect.Text = connected ? T("Trennen") : T("Verbinden");
        UiTheme.SetEnabledVisual(_btnConnect, !_busy && !live);
        UiTheme.SetEnabledVisual(_btnAll, connected && !_busy && !live && !rec);
        UiTheme.SetEnabledVisual(_btnSend, connected && !_busy && !live && !rec);
        UiTheme.SetEnabledVisual(_btnLive, connected && (!_busy || live) && !rec);
        UiTheme.SetEnabledVisual(_btnCells, connected && !_cellsBusy && (!_busy || live) && !rec);
        _btnLive.Text = live ? T("Live ■") : T("Live ▶");
        UiTheme.ApplyButtonStyle(_btnLive, live ? UiTheme.ButtonStyle.Filled : UiTheme.ButtonStyle.Outlined);
    }

    private void SetStatus(string text) => RunOnUiThread(() => _status.Text = text);

    private void AppendLog(string line)
    {
        RunOnUiThread(() =>
        {
            _logLines.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {line}");
            while (_logLines.Count > 150) _logLines.Dequeue();
            _log.Text = string.Join("\n", _logLines.Reverse());
        });
    }

    private static string? F(double? v, string fmt) => v is double d ? d.ToString(fmt) : null;

    /// <summary>Farbe für die Zell-Differenz: grün bis 20 mV, orange bis 50 mV, darüber rot.</summary>
    private static Color DeltaColor(double mv) =>
        mv <= 20 ? UiTheme.Good : mv <= 50 ? UiTheme.Warn : UiTheme.Bad;

    private static string CellName(int i) =>
        Tf("Zelle {0} · Modul {1}", i + 1,
           AppSession.IsIMiev ? IMievCan.ModuleOfCell(i) + 1 : i / MiiBmsDids.CellsPerModule + 1);

    private void RenderSnapshot()
    {
        var s = _snapshot;

        // --- Übersicht
        // Anzeige-SoC wie im Kombiinstrument, absoluter SoC (Bruttokapazität) als Zusatzzeile
        _tSoc.SetValue(F(s.SocDisplay ?? s.SocAbsolute, "F1"),
            s.SocDisplay is null
                ? (s.SocAbsolute is null ? null : T("absolut (Anzeige-SoC nicht verfügbar)"))
                : s.SocAbsolute is double abs ? Tf("absolut {0:F1} %", abs) : T("wie im Kombiinstrument"));
        _vehicle.Text = s.Vin is not null ? $"VIN {s.Vin}" : AppSession.IsIMiev ? T("i-MiEV / C-Zero / iOn · nur Mithören") : "";
        _vehicle.Visibility = _vehicle.Text.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        SohShareClient.RememberVin(this, s.Vin); // nur das Modelljahr wird gemerkt, nie die FIN
        BatterySetting.OnBmsCapacity(this, s.CapacityAh); // erkennt 18,7 / 36,8 kWh
        _tPower.SetValue(F(s.PowerKw, "F2"), s.PowerKw switch
        {
            > 0.05 => T("Entladen"),
            < -0.05 => T("Laden / Rekuperation"),
            null => null,
            _ => T("Ruhe")
        });
        _tVoltage.SetValue(F(s.PackVoltage, "F1"));
        _tCurrent.SetValue(F(s.PackCurrent, "F1"));
        _tTemp.SetValue(F(s.PackTemp, "F1"));

        // Min/Max: wenn alle Zellen gelesen sind, daraus (mit Zellnummer), sonst aus den Summen-DIDs
        var cells = s.CellVoltages.Select((v, i) => (v, i)).Where(x => x.v.HasValue).ToArray();
        (double? v, int? i) max = (s.CellVoltageMax, null), min = (s.CellVoltageMin, null);
        if (cells.Length > 0 && s.CellVoltageMax is null)
        {
            var mx = cells.MaxBy(x => x.v!.Value);
            var mn = cells.MinBy(x => x.v!.Value);
            max = (mx.v, mx.i);
            min = (mn.v, mn.i);
        }
        else if (cells.Length > 0)
        {
            // Zellnummer zuordnen, wenn die Zellwerte zur Summe passen
            var mx = cells.MaxBy(x => x.v!.Value);
            var mn = cells.MinBy(x => x.v!.Value);
            if (Math.Abs(mx.v!.Value - max.v!.Value) < 0.0005) max.i = mx.i;
            if (min.v is double mv && Math.Abs(mn.v!.Value - mv) < 0.0005) min.i = mn.i;
        }
        double? deltaMv = max.v - min.v is double dd ? dd * 1000 : null;

        _tCellMax.SetValue(F(max.v, "F3"), max.i is int a ? CellName(a) : null);
        _tCellMin.SetValue(F(min.v, "F3"), min.i is int b ? CellName(b) : null);
        _tDelta.SetValue(F(deltaMv, "F0"),
            T("Max − Min"),
            deltaMv is double d1 ? DeltaColor(d1) : null);

        _tCapacity.SetValue(F(s.CapacityAh, "F1"), s.CapacityAh is null ? null : Tf("von {0:F0} Ah neu", AppSession.IsIMiev ? IMievCan.NominalCapacityAh : MiiBmsDids.NominalCapacityAh));
        _tSoh.SetValue(F(s.SohPercent, "F1"));
        _tCharged.SetValue(s.Counters is { } c1 ? c1.KWhCharged.ToString("F0") : null);
        _tDischarged.SetValue(s.Counters is { } c2 ? c2.KWhDischarged.ToString("F0") : null);

        // --- Zellen

        bool imiev = AppSession.IsIMiev;
        _cellsTime.Text = s.CellsReadAt is DateTime t
            ? imiev
                ? Tf("Zellen mitgehört um {0:HH:mm:ss} ({1} von {2})", t, cells.Length, IMievCan.CellCount)
                : Tf("Alle Zellen gelesen um {0:HH:mm:ss} (Einzelabfragen, nicht zeitgleich)", t)
            : T("Zellen noch nicht gelesen");
        int maxCell = cells.Length > 0 ? cells.MaxBy(x => x.v!.Value).i : -1;
        int minCell = cells.Length > 0 ? cells.MinBy(x => x.v!.Value).i : -1;
        if (imiev)
        {
            _bars.SetValues(IMievBarSlots(s.CellVoltages, out var slotToCell), 8);
            _bars.SlotToCell = slotToCell;
            _moduleTable.SetText(BuildIMievModuleTable(s, maxCell, minCell), TextView.BufferType.Spannable);
        }
        else
        {
            _bars.SlotToCell = null;
            _bars.SetValues(s.CellVoltages, MiiBmsDids.CellsPerModule);
            _moduleTable.SetText(BuildModuleTable(s, maxCell, minCell), TextView.BufferType.Spannable);
        }
        _cellLegend.Text = imiev ? T("X-Achse: Modul 1–12 (je 8 Zellen, Modul 6 und 12 je 4)") : T("X-Achse: Modul 1–14 (je 6 Zellen)");
        // i-MiEV: 8 Spalten in Volt → etwas kleinere Schrift, damit die Zeile aufs Display passt
        _moduleTable.SetTextSize(Android.Util.ComplexUnitType.Sp, imiev ? 10.5f : 12f);
        _tempGrid.Visibility = imiev ? ViewStates.Gone : ViewStates.Visible;
        ((View)_imievTemps.Parent!).Visibility = imiev ? ViewStates.Visible : ViewStates.Gone;
        if (imiev) _imievTemps.Text = IMievTempText(s);

        if (s.CellSoh.Any(x => x.HasValue))
        {
            var soh = s.CellSoh.Where(x => x.HasValue).Select(x => x!.Value).ToArray();
            _cellSoh.Text = Tf("Zell-SoH: min {0:F1} %  ·  max {1:F1} %", soh.Min(), soh.Max());
            _cellSoh.Visibility = ViewStates.Visible;
        }
        else _cellSoh.Visibility = ViewStates.Gone;

        var temps = s.CellTemps.Where(x => x.HasValue).Select(x => x!.Value).ToArray();
        double? tMax = temps.Length > 0 ? temps.Max() : null, tMin = temps.Length > 0 ? temps.Min() : null;
        for (int i = 0; i < _tempTiles.Length; i++)
        {
            var v = s.CellTemps[i];
            Color? col = v is double tv && temps.Length > 1 && tMax != tMin
                ? tv == tMax ? UiTheme.MaxMark : tv == tMin ? UiTheme.MinMark : null
                : null;
            _tempTiles[i].SetValue(F(v, "F1"), null, col);
        }
    }

    /// <summary>Tabelle Modul × Zelle, höchste Zelle rot, niedrigste orange.</summary>
    private static SpannableStringBuilder BuildModuleTable(BmsSnapshot s, int maxIdx, int minIdx)
    {
        var sb = new SpannableStringBuilder();
        sb.Append("      Z1    Z2    Z3    Z4    Z5    Z6\n");
        for (int m = 0; m < MiiBmsDids.ModuleCount; m++)
        {
            sb.Append($"M{m + 1,-3} ");
            for (int col = 0; col < MiiBmsDids.CellsPerModule; col++)
            {
                int i = m * MiiBmsDids.CellsPerModule + col;
                string txt = s.CellVoltages[i] is double v ? $"{v:F3} " : "  –   ";
                int start = sb.Length();
                sb.Append(txt);
                if (i == maxIdx || i == minIdx)
                {
                    var c = i == maxIdx ? UiTheme.MaxMark : UiTheme.MinMark;
                    sb.SetSpan(new ForegroundColorSpan(c), start, start + 5, SpanTypes.ExclusiveExclusive);
                    sb.SetSpan(new StyleSpan(TypefaceStyle.Bold), start, start + 5, SpanTypes.ExclusiveExclusive);
                }
            }
            if (m < MiiBmsDids.ModuleCount - 1) sb.Append("\n");
        }
        return sb;
    }

    // ================================================================ Aktionen

    private async Task RunBusy(string status, Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        SetStatus(status);
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is ObdException or TimeoutException or Java.IO.IOException or Java.Lang.SecurityException)
        {
            SetStatus(T("Fehler: ") + ex.Message);
            AppendLog("FEHLER " + ex.Message);
        }
        finally
        {
            _busy = false;
            RunOnUiThread(() =>
            {
                _progress.Visibility = ViewStates.Invisible;
                UpdateButtons();
                RenderSnapshot();
            });
        }
    }

    private async Task ConnectAsync()
    {
        // Läuft gerade das automatische Neuverbinden, übernimmt der Knopf: Versuch abwarten, dann selbst verbinden
        if (AppSession.Reconnecting || AppSession.ReconnectBusy)
        {
            AppSession.CancelReconnect();
            for (int i = 0; i < 80 && AppSession.ReconnectBusy; i++) await Task.Delay(250);
            if (_elm is not null) return; // der laufende Versuch hat geklappt
        }
        if (_elm is not null)
        {
            await DisconnectAsync();
            return;
        }
        _autoConnectSuppressed = false; // von Hand verbunden → Automatik-Modus wieder erlaubt
        SetConnecting(true);
        try { await ConnectCoreAsync(); }
        finally { SetConnecting(false); }
    }

    private async Task ConnectCoreAsync()
    {
        if (!EnsurePermissions()) return;
        if (AppSession.SohJobBusy)
        {
            // Hintergrundprüfung (SOH) hält den Adapter kurz belegt → bis zu 30 s warten
            SetStatus(T("Hintergrundprüfung belegt den Adapter, warte …"));
            for (int i = 0; i < 60 && AppSession.SohJobBusy; i++) await Task.Delay(500);
            if (AppSession.SohJobBusy)
            {
                SetStatus(T("Adapter ist noch belegt. Bitte gleich erneut versuchen."));
                return;
            }
        }

        var manager = (BluetoothManager?)GetSystemService(BluetoothService);
        var adapter = manager?.Adapter;
        if (adapter is null || !adapter.IsEnabled)
        {
            SetStatus(T("Bluetooth ist aus oder nicht vorhanden."));
            return;
        }

        var kind = AppSession.AdapterKind;

        // 1. Zuletzt verwendeten Adapter direkt versuchen (schnell, kein Scan)
        if (AdapterConnector.Stored(adapter, kind) is { } stored)
        {
            await ConnectToAsync(stored);
            if (_elm is not null) return;
            SetStatus(Tf("{0} nicht erreichbar – suche weitere Adapter …", stored.Label));
        }

        // 2. Suchen: gekoppelte Classic-Adapter und/oder BLE-Scan
        _busy = true;
        UpdateButtons();
        _progress.Visibility = ViewStates.Visible;
        if (kind != AdapterKind.Classic)
            SetStatus(AdapterConnector.CanScan(this)
                ? Tf("Suche Bluetooth-LE-Adapter ({0:0} s) …", AdapterConnector.ScanDuration.TotalSeconds)
                : T("Keine Scan-Berechtigung – nur gekoppelte Geräte."));
        List<AdapterCandidate> found;
        try
        {
            found = await AdapterConnector.DiscoverAsync(this, adapter, kind);
        }
        finally
        {
            _busy = false;
            _progress.Visibility = ViewStates.Invisible;
            UpdateButtons();
        }

        if (found.Count == 0)
        {
            SetStatus(kind == AdapterKind.Classic
                ? T("Kein gekoppeltes Gerät. Bitte OBDLink LX zuerst in den Bluetooth-Einstellungen koppeln.")
                : T("Kein Adapter gefunden. Steckt er, ist die Zündung an und Bluetooth eingeschaltet?"));
            return;
        }

        // Genau ein OBD-artiger Adapter → automatisch nehmen, sonst Auswahl anzeigen
        var obd = found.Where(c => c.LooksLikeObd).ToList();
        if (obd.Count == 1)
        {
            await ConnectToAsync(obd[0]);
            return;
        }

        var names = found.Select(c => c.Label).ToArray();
        new AlertDialog.Builder(this)
            .SetTitle(T("Adapter wählen"))!
            .SetItems(names, async (_, e) => await ConnectToAsync(found[e.Which]))!
            .Show();
    }

    private async Task ConnectToAsync(AdapterCandidate device)
    {
        await RunBusy(Tf("Verbinde mit {0} …", device.Label), async () =>
        {
            SetConnecting(true, device.Label);
            try { await ConnectToCoreAsync(device); }
            finally { SetConnecting(false); }
        });
        if (_elm is not null) await AfterConnectedAsync();
    }

    private async Task ConnectToCoreAsync(AdapterCandidate device)
    {
        {
            var transport = await AdapterConnector.ConnectAsync(this, device);
            var elm = new Elm327Client(transport);
            elm.Log += AppendLog;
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
            AdapterConnector.Remember(this, device);

            var volt = (await elm.SendRawAsync("ATRV")).Trim();
            var num = volt.TrimEnd('V', 'v').Trim().Replace(',', '.');
            RunOnUiThread(() => _t12V.SetValue(
                double.TryParse(num, System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out var v12)
                    ? v12.ToString("F1") : null));
            SetStatus(Tf("Verbunden · {0}", elm.AdapterInfo));

            if (AppSession.IsIMiev)
            {
                await ReadIMievOnceAsync(cells: true); // nur mithören, keine Anfragen ans Auto
                return;
            }
            SetStatus(T("Lese Fahrzeugdaten …"));
            await _reader!.ReadVehicleInfoAsync(_snapshot);
            await ReadOdometerForFunAsync(elm);
            if (AppSession.SohEnabled)
            {
                SetStatus(T("Erfasse SOH-Datenpunkt …"));
                if (await AppSession.CaptureSohPointAsync(this, T("Verbinden"))) RunOnUiThread(RenderSoh);
            }
            SetStatus(Tf("Verbunden · {0}", elm.AdapterInfo));
        }
    }

    private async Task DisconnectAsync()
    {
        _autoConnectSuppressed = true; // bewusst getrennt → Automatik-Modus verbindet nicht gleich wieder
        _liveWanted = false;
        _liveCts?.Cancel();
        StopSprint();
        // Manuelles Trennen beendet auch eine laufende Aufzeichnung,
        // bevor der Adapter freigegeben wird.
        if (AppSession.IsRecording)
        {
            SetStatus(T("Aufzeichnung wird beendet …"));
            await AppSession.StopRecordingAsync();
            RecordingService.Stop(this);
        }
        if (AppSession.SohEnabled && _elm is not null)
        {
            SetStatus(T("Erfasse SOH-Datenpunkt …"));
            await AppSession.CaptureSohPointAsync(this, T("Trennen"));
            RenderSoh();
        }
        AppSession.CancelReconnect();
        var elm = _elm;
        AppSession.SetConnection(null);
        if (elm is not null) await elm.DisposeAsync();
        _snapshot.Vin = null;
        SetStatus(T("Getrennt"));
        RenderSnapshot();
        UpdateButtons();
    }

    private Task ReadAllAsync() =>
        RunBusy(T("Lese BMS …"), async () =>
        {
            if (AppSession.IsIMiev)
            {
                await ReadIMievOnceAsync(cells: true);
                return;
            }
            var r = _reader!;
            await r.ReadSummaryAsync(_snapshot);
            RunOnUiThread(RenderSnapshot);

            await ReadCellsCoreAsync(r);

            SetStatus(T("Kapazität / SoH …"));
            await r.ReadCapacityAsync(_snapshot);
            if (_elm is { } e) await ReadOdometerForFunAsync(e);
            UpdateFunValues(null, _snapshot.Counters?.KWhCharged, _snapshot.Counters?.KWhDischarged);

            SetStatus(Tf("Fertig · {0:HH:mm:ss}", DateTime.Now));
        });

    /// <summary>
    /// Alle 84 Zellspannungen + Temperatursensoren am Stück (Knopf „Zellen auslesen“).
    /// Läuft der Live-Modus, wird parallel gelesen – die Anfragen wechseln sich am Adapter ab.
    /// </summary>
    private async Task ReadCellsAsync()
    {
        if (AppSession.IsIMiev)
        {
            // Live hört die Zellen ohnehin bei jedem Durchgang mit
            if (_liveCts is null && !_busy && _elm is not null)
                await RunBusy(T("Höre Zellen mit …"), () => ReadIMievOnceAsync(cells: true));
            return;
        }
        if (_cellsBusy || _reader is not { } reader) return;
        _cellsBusy = true;
        UpdateButtons();
        try
        {
            if (_liveCts is not null)
            {
                await Task.Run(() => ReadCellsCoreAsync(reader));
                SetStatus(Tf("Zellen gelesen · {0:HH:mm:ss}", DateTime.Now));
            }
            else
            {
                await RunBusy(T("Lese Zellen …"), async () =>
                {
                    await ReadCellsCoreAsync(reader);
                    SetStatus(Tf("Zellen gelesen · {0:HH:mm:ss}", DateTime.Now));
                });
            }
        }
        catch (Exception ex) { SetStatus(T("Fehler: ") + ex.Message); }
        finally
        {
            _cellsBusy = false;
            RunOnUiThread(UpdateButtons);
        }
    }

    private async Task ReadCellsCoreAsync(BmsReader r, CancellationToken ct = default)
    {
        RunOnUiThread(() => { _progress.Progress = 0; _progress.Visibility = ViewStates.Visible; });
        var progress = new Progress<int>(n =>
        {
            _status.Text = Tf("Zellspannungen {0}/{1} …", n, MiiBmsDids.CellCount);
            _progress.Progress = n;
        });
        try
        {
            await r.ReadCellVoltagesAsync(_snapshot, progress, ct);
            SetStatus(T("Temperaturen …"));
            await r.ReadTemperaturesAsync(_snapshot, ct);
        }
        finally
        {
            RunOnUiThread(() => { _progress.Visibility = ViewStates.Invisible; RenderSnapshot(); });
        }
    }

    /// <summary>
    /// Live-Modus: nur die Übersicht (BMS-Zusammenfassung) im eingestellten Abstand
    /// (<see cref="AppSession.LiveIntervalSeconds"/>, schnellstens 1 s). Einzelzellen liest „Zellen auslesen“.
    /// </summary>
    private void ToggleLive()
    {
        if (_liveCts is not null)
        {
            _liveWanted = false; // vom Nutzer beendet
            _liveCts.Cancel();
            return;
        }
        if (_reader is null || _busy) return;

        _liveWanted = true;
        var cts = _liveCts = new CancellationTokenSource();
        _busy = true;
        UpdateButtons();
        _ = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    if (_reader is not { } reader) break;
                    var t0 = DateTime.UtcNow;
                    IMievReadResult? ir = null;
                    if (AppSession.IsIMiev)
                    {
                        if (_elm is not { } ie) break;
                        ir = await new IMievReader(ie).ReadAsync(_snapshot, cells: true, cts.Token);
                    }
                    else await reader.ReadSummaryAsync(_snapshot, cts.Token);
                    RunOnUiThread(RenderSnapshot);
                    if (!_cellsBusy) SetStatus(ir is { } irr
                        ? Tf("Live · {0:HH:mm:ss} · {1}", DateTime.Now, IMievReader.Describe(irr))
                        : Tf("Live · {0:HH:mm:ss}", DateTime.Now));
                    // fester Takt: Wartezeit = Intervall minus Lesedauer (dauert das Lesen länger, sofort weiter)
                    var wait = t0 + TimeSpan.FromSeconds(AppSession.LiveIntervalSeconds) - DateTime.UtcNow;
                    await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(50), cts.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                SetStatus(T("Live gestoppt: ") + ex.Message);
            }
            finally
            {
                _liveCts = null;
                _busy = false;
                RunOnUiThread(UpdateButtons);
            }
        });
    }

    private Task SendManualAsync()
    {
        var cmd = _manual.Text?.Trim() ?? "";
        if (cmd.Length == 0) return Task.CompletedTask;
        if (!Elm327Client.IsSafeManualCommand(cmd))
        {
            SetStatus(T("Gesperrt: Nur AT-Befehle und Lesen (22xxxx) sind erlaubt."));
            return Task.CompletedTask;
        }
        return RunBusy(T("Sende …"), async () =>
        {
            var resp = await _elm!.SendRawAsync(cmd.Replace(" ", "").ToUpperInvariant(), TimeSpan.FromSeconds(3));
            SetStatus($"{cmd} → {resp.Replace("\r", " ").Trim()}");
        });
    }

    // ================================================================ Berechtigungen

    private bool _scanPermissionAsked;

    private bool EnsurePermissions()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            // Verbinden ist Pflicht, Scannen (für BLE-Adapter) wird mit abgefragt
            const string connect = Android.Manifest.Permission.BluetoothConnect;
            const string scan = Android.Manifest.Permission.BluetoothScan;
            bool needScan = AppSession.AdapterKind != AdapterKind.Classic && CheckSelfPermission(scan) != Permission.Granted;
            if (CheckSelfPermission(connect) == Permission.Granted && (!needScan || _scanPermissionAsked)) return true;
            _scanPermissionAsked = true;
            RequestPermissions(needScan ? [connect, scan] : [connect], PermissionRequestCode);
            return false;
        }

        // Android ≤ 11: Bluetooth steht im Manifest, BLE-Scan braucht aber den Standort
        const string loc = Android.Manifest.Permission.AccessFineLocation;
        if (AppSession.AdapterKind == AdapterKind.Classic || CheckSelfPermission(loc) == Permission.Granted
            || _scanPermissionAsked) return true;
        _scanPermissionAsked = true;
        RequestPermissions([loc], PermissionRequestCode);
        return false;
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == RecordPermissionRequestCode)
        {
            OnRecordPermissionsResult(permissions, grantResults);
            return;
        }
        if (requestCode != PermissionRequestCode) return;

        // Index 0 ist BLUETOOTH_CONNECT (Android 12+) bzw. der Standort für den BLE-Scan (≤ 11)
        bool connectGranted = !OperatingSystem.IsAndroidVersionAtLeast(31)
                              || (grantResults.Length > 0 && grantResults[0] == Permission.Granted);
        if (connectGranted)
            _ = ConnectAsync();
        else
            SetStatus(T("Ohne Bluetooth-Berechtigung keine Verbindung möglich."));
    }

    protected override void OnDestroy()
    {
        _liveCts?.Cancel();
        _sprintCts?.Cancel();
        AppSession.ConnectionChanged -= OnSessionChanged;
        AppSession.Reconnected -= OnReconnected;
        AppSession.RecordingStateChanged -= OnSessionChanged;
        AppSession.SampleRecorded -= OnSampleRecorded;
        AppSession.RecordingFinished -= OnRecordingFinished;
        AppSession.SohAttempted -= OnSohDataChanged;
        AppSession.Soh(this).Changed -= OnSohDataChanged;
        StopGnssDisplay();
        AppSession.ChargeChanged -= OnChargeChanged;
        AppSession.ChargeChecked -= OnChargeChecked;
        // Während einer Aufzeichnung bleibt die Verbindung bestehen (der Dienst nutzt sie weiter),
        // ebenso während eines Ladevorgangs (der Hintergrund trennt nach dem Ladeende)
        if (IsFinishing && !AppSession.IsRecording) AppSession.CancelReconnect();
        if (IsFinishing && !AppSession.IsRecording && !AppSession.HandOverToBackground() && _elm is { } elm)
        {
            AppSession.SetConnection(null);
            _ = elm.DisposeAsync();
        }
        base.OnDestroy();
    }

    /// <summary>Kleiner Adapter für Fenster-Insets (randlose Darstellung ab Android 15).</summary>
    private sealed class InsetsListener(Action<View, WindowInsets> apply)
        : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            apply(v, insets);
            return insets;
        }
    }
}
