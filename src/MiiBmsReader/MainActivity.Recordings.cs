using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Window;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>Seiten „Fahrten“ (Aufzeichnung starten/stoppen, Liste) und Fahrt-Details (Diagramm, Karte, Export).</summary>
public partial class MainActivity
{
    private const int RecordPermissionRequestCode = 43;
    private const int SaveCsvRequestCode = 44;

    private static readonly (int Seconds, string Label)[] IntervalOptions =
        [(5, "5 Sekunden"), (10, "10 Sekunden"), (30, "30 Sekunden"), (60, "1 Minute")];
    private static readonly (int Seconds, string Label)[] CellOptions =
        [(60, "jede Minute"), (300, "alle 5 Minuten"), (0, "nie")];

    // Fahrten-Seite
    private Spinner _spInterval = null!, _spCells = null!;
    private Button _btnRecord = null!;
    private TextView _recHint = null!, _recSoc = null!, _gnss = null!;
    private View _gnssDot = null!;
    private bool _gnssActive;
    private readonly Android.OS.Handler _ui = new(Android.OS.Looper.MainLooper!);
    private LinearLayout _recLive = null!, _tripList = null!;
    private TileView _rDuration = null!, _rDistance = null!, _rPoints = null!;

    // Detail-Seite
    private RecordingMeta? _detail;
    private List<RecordSample> _detailSamples = [];
    private TextView _dName = null!, _dDate = null!, _dPlaces = null!;
    private TileView _dDuration = null!, _dDistance = null!, _dSoc = null!, _dMaxSpeed = null!,
                     _dEnergy = null!, _dConsumption = null!, _dPoints = null!, _dOdo = null!;
    private TextView _dTabChart = null!, _dTabMap = null!;
    private LinearLayout _dChartBox = null!, _dMapBox = null!;
    private Spinner _spParamA = null!, _spParamB = null!;
    private TextView _xTime = null!, _xDist = null!;
    private LineChartView _chart = null!;
    private TrackMapView? _map;
    private TextView _mapLegendMax = null!, _mapLegendMin = null!;
    private View _mapLegendBar = null!;
    private Spinner _spMapColor = null!;
    private List<MapColorOption> _mapOptions = [];
    private string _mapColorKey = "speed";
    private List<RecordChannel> _chartChannels = [];
    private LineChartView.XAxis _xAxis = LineChartView.XAxis.Time;
    private string? _pendingSaveCsv;

    // ================================================================ Seite: Fahrten

    private View BuildTripsPage()
    {
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };

        page.AddView(UiTheme.SectionTitle(this, T("Aufzeichnung")));
        var card = UiTheme.Card(this);

        // GNSS-Signalqualität
        var gnssRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        gnssRow.SetGravity(GravityFlags.CenterVertical);
        _gnssDot = new View(this) { Background = UiTheme.Rounded(this, UiTheme.Outline, 6) };
        gnssRow.AddView(_gnssDot, new LinearLayout.LayoutParams(Dp(12), Dp(12)) { RightMargin = Dp(8) });
        _gnss = UiTheme.Text(this, 14, UiTheme.TextPrimary);
        _gnss.Text = T("GNSS: –");
        gnssRow.AddView(_gnss, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        gnssRow.SetPadding(0, 0, 0, Dp(8));
        card.AddView(gnssRow);

        _spInterval = MakeSpinner(IntervalOptions.Select(o => T(o.Label)));
        _spInterval.SetSelection(Math.Max(0, Array.FindIndex(IntervalOptions, o => o.Seconds == AppSession.IntervalSeconds)));
        _spInterval.ItemSelected += (_, e) =>
        {
            AppSession.IntervalSeconds = IntervalOptions[e.Position].Seconds;
            AppSession.SaveSettings(this);
        };
        card.AddView(LabeledRow(T("Intervall"), _spInterval));

        _spCells = MakeSpinner(CellOptions.Select(o => T(o.Label)));
        _spCells.SetSelection(Math.Max(0, Array.FindIndex(CellOptions, o => o.Seconds == AppSession.CellsEverySeconds)));
        _spCells.ItemSelected += (_, e) =>
        {
            AppSession.CellsEverySeconds = CellOptions[e.Position].Seconds;
            AppSession.SaveSettings(this);
        };
        card.AddView(LabeledRow(T("Alle 84 Zellen lesen"), _spCells));

        _recHint = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        _recHint.SetPadding(0, Dp(6), 0, Dp(10));
        card.AddView(_recHint);

        _btnRecord = UiTheme.StyledButton(this, T("● Aufzeichnung starten"), UiTheme.ButtonStyle.Filled);
        _btnRecord.Click += (_, _) => ToggleRecording();
        card.AddView(_btnRecord, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(48)));

        _recLive = new LinearLayout(this) { Orientation = Orientation.Vertical, Visibility = ViewStates.Gone };
        _recLive.SetPadding(0, Dp(12), 0, 0);
        _rDuration = new TileView(this, T("Dauer"), "", 18);
        _rDistance = new TileView(this, T("Distanz"), "km", 18);
        _rPoints = new TileView(this, T("Punkte"), "", 18);
        _recLive.AddView(TileRow(_rDuration, _rDistance, _rPoints));
        _recSoc = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        _recLive.AddView(_recSoc);
        card.AddView(_recLive);

        page.AddView(card);

        page.AddView(UiTheme.SectionTitle(this, T("Gespeicherte Fahrten")));
        _tripList = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.AddView(_tripList);

        RenderRecordingControls();
        return page;
    }

    private Spinner MakeSpinner(IEnumerable<string> items)
    {
        var sp = new Spinner(this);
        var adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem, items.ToList());
        adapter.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        sp.Adapter = adapter;
        return sp;
    }

    private LinearLayout LabeledRow(string label, View control)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        var t = UiTheme.Text(this, 14, UiTheme.TextPrimary);
        t.Text = label;
        row.AddView(t, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        row.AddView(control, new LinearLayout.LayoutParams(Dp(170), ViewGroup.LayoutParams.WrapContent));
        return row;
    }

    private static string FormatDuration(TimeSpan d) => $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}";

    private void RenderRecordingControls()
    {
        if (_btnRecord is null) return;
        bool rec = AppSession.IsRecording;
        _btnRecord.Text = rec ? T("■ Aufzeichnung stoppen") : T("● Aufzeichnung starten");
        _btnRecord.Background = UiTheme.Pressable(this, rec ? UiTheme.Bad : UiTheme.Primary, 22);
        _spInterval.Enabled = !rec;
        _spCells.Enabled = !rec;
        UiTheme.SetEnabledVisual(_btnRecord, rec || _elm is not null); // Start nur mit Verbindung, Stopp immer

        _recHint.Text = rec
            ? (AppSession.LastRecordingError is { } err ? Tf("Fahrzeugdaten: {0}", err) : T("Läuft auch bei gesperrtem Bildschirm weiter."))
            : _elm is null
                ? T("Zum Aufzeichnen zuerst mit dem Fahrzeug verbinden.")
                : T("Fahrzeug, Akku und GPS werden aufgezeichnet.");

        _recLive.Visibility = rec ? ViewStates.Visible : ViewStates.Gone;
        if (rec && AppSession.CurrentRecording is { } m)
        {
            _rDuration.SetValue(FormatDuration(m.Duration));
            _rDistance.SetValue(m.EffectiveDistanceKm.ToString("F1"),
                m.DistanceFromOdometer ? T("laut km-Stand") : m.GpsSamples == 0 ? T("GPS sucht …") : null);
            _rPoints.SetValue(m.SampleCount.ToString());
            _recSoc.Text = m.SocStart is double a && m.SocEnd is double b ? Tf("SoC {0:F1} % → {1:F1} %", a, b) : "";
        }
        else if (rec)
        {
            _rDuration.SetValue("0:00:00");
            _rDistance.SetValue("0.0");
            _rPoints.SetValue("0");
            _recSoc.Text = "";
        }
    }

    private void RefreshTripList()
    {
        if (_tripList is null) return;
        _tripList.RemoveAllViews();
        var list = AppSession.Store(this).List();
        if (list.Count == 0)
        {
            var empty = UiTheme.Text(this, 14, UiTheme.TextSecondary);
            empty.Text = T("Noch keine Fahrten aufgezeichnet.");
            empty.SetPadding(Dp(4), 0, 0, 0);
            _tripList.AddView(empty);
            return;
        }

        foreach (var m in list)
        {
            bool running = AppSession.IsRecording && AppSession.CurrentRecording?.Id == m.Id;
            var card = UiTheme.Card(this);
            card.Background = UiTheme.Pressable(this, UiTheme.Surface, 14, running ? UiTheme.Bad : UiTheme.Outline);
            card.Clickable = true;

            var name = UiTheme.Text(this, 16, UiTheme.TextPrimary, bold: true);
            name.Text = running ? "● " + m.Name : m.Name;
            card.AddView(name);

            var parts = new List<string> { FormatDuration(m.Duration) + " h", $"{m.EffectiveDistanceKm:F1} km" };
            if (m.SocStart is double a && m.SocEnd is double b) parts.Add(Tf("SoC {0:F0} → {1:F0} %", a, b));
            if (m.MaxSpeedKmh is double v) parts.Add(Tf("max {0:F0} km/h", v));
            var info = UiTheme.Text(this, 13, UiTheme.TextSecondary);
            info.Text = string.Join("  ·  ", parts);
            card.AddView(info);
            if (m.StartPlace is not null || m.EndPlace is not null)
            {
                var places = UiTheme.Text(this, 13, UiTheme.TextSecondary);
                places.Text = $"{m.StartPlace ?? "?"} → {m.EndPlace ?? "?"}";
                places.SetMaxLines(2);
                card.AddView(places);
            }

            if (!running) card.Click += (_, _) => OpenTrip(m.Id);
            var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = Dp(10)
            };
            _tripList.AddView(card, lp);
        }
    }

    // ---------------------------------------------------------------- Start / Stopp

    private void ToggleRecording()
    {
        if (AppSession.IsRecording)
        {
            RecordingService.Stop(this);
            return;
        }
        if (_elm is null)
        {
            SetStatus(T("Aufzeichnung nur mit Fahrzeugverbindung möglich – bitte zuerst verbinden."));
            return;
        }
        _liveWanted = false;
        if (_liveCts is not null) _liveCts.Cancel(); // Live-Modus und Aufzeichnung nicht gleichzeitig

        var needed = new List<string>();
        if (CheckSelfPermission(Android.Manifest.Permission.AccessFineLocation) != Permission.Granted)
        {
            needed.Add(Android.Manifest.Permission.AccessFineLocation);
            needed.Add(Android.Manifest.Permission.AccessCoarseLocation);
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(33)
            && CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Permission.Granted)
            needed.Add(Android.Manifest.Permission.PostNotifications);

        if (needed.Count > 0)
        {
            RequestPermissions(needed.ToArray(), RecordPermissionRequestCode);
            return;
        }
        StartRecordingService();
    }

    private void OnRecordPermissionsResult(string[] permissions, Permission[] grantResults)
    {
        bool location = CheckSelfPermission(Android.Manifest.Permission.AccessFineLocation) == Permission.Granted
                     || CheckSelfPermission(Android.Manifest.Permission.AccessCoarseLocation) == Permission.Granted;
        if (!location)
        {
            SetStatus(T("Ohne Standort-Berechtigung ist keine Aufzeichnung möglich."));
            return;
        }
        StartRecordingService();
    }

    private void StartRecordingService()
    {
        if (_elm is null) return; // Verbindung inzwischen getrennt
        RecordingService.Start(this);
        SetStatus(T("Aufzeichnung gestartet"));
    }

    // ================================================================ Seite: Fahrt-Details

    private View BuildTripDetailPage()
    {
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };

        var back = UiTheme.Text(this, 15, UiTheme.Primary, bold: true);
        back.Text = T("‹ Alle Fahrten");
        back.SetPadding(Dp(4), Dp(12), Dp(12), Dp(4));
        back.Click += (_, _) => ShowPage(Page.Trips);
        page.AddView(back);

        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        var titles = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _dName = UiTheme.Text(this, 20, UiTheme.TextPrimary, bold: true);
        _dDate = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        _dPlaces = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        titles.AddView(_dName);
        titles.AddView(_dDate);
        titles.AddView(_dPlaces);
        head.AddView(titles, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        var rename = UiTheme.StyledButton(this, T("Umbenennen"), UiTheme.ButtonStyle.Outlined);
        rename.SetTextSize(Android.Util.ComplexUnitType.Sp, 13);
        rename.Click += (_, _) => RenameTrip();
        head.AddView(rename, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(38)));
        head.SetPadding(Dp(4), Dp(4), 0, Dp(8));
        page.AddView(head);

        _dDuration = new TileView(this, T("Dauer"), "h", 20);
        _dDistance = new TileView(this, T("Distanz"), "km", 20);
        page.AddView(TileRow(_dDuration, _dDistance));
        _dSoc = new TileView(this, T("SoC Start → Ende"), "%", 20);
        _dMaxSpeed = new TileView(this, T("Höchstgeschwindigkeit"), "km/h", 20);
        page.AddView(TileRow(_dSoc, _dMaxSpeed));
        _dEnergy = new TileView(this, T("Energie (netto)"), "kWh", 20);
        _dConsumption = new TileView(this, T("Verbrauch"), "kWh/100 km", 20);
        page.AddView(TileRow(_dEnergy, _dConsumption));
        _dPoints = new TileView(this, T("Messpunkte"), "", 20);
        _dOdo = new TileView(this, T("Kilometerstand"), "km", 20);
        page.AddView(TileRow(_dPoints, _dOdo));

        var actions = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        var share = UiTheme.StyledButton(this, T("CSV teilen"), UiTheme.ButtonStyle.Filled);
        share.Click += (_, _) => ShareCsv();
        var save = UiTheme.StyledButton(this, T("Speichern …"), UiTheme.ButtonStyle.Outlined);
        save.Click += (_, _) => SaveCsvAs();
        var del = UiTheme.StyledButton(this, T("Löschen"), UiTheme.ButtonStyle.Outlined);
        del.SetTextColor(UiTheme.Bad);
        del.Background = UiTheme.Pressable(this, UiTheme.Surface, 22, UiTheme.Bad);
        del.Click += (_, _) => DeleteTrip();
        foreach (var (b, i) in new[] { (share, 0), (save, 1), (del, 2) })
        {
            var lp = new LinearLayout.LayoutParams(0, Dp(44), 1);
            if (i > 0) lp.LeftMargin = Dp(8);
            actions.AddView(b, lp);
        }
        actions.SetPadding(0, Dp(4), 0, Dp(12));
        page.AddView(actions);

        // Umschalter Diagramm / Karte
        var seg = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        seg.Background = UiTheme.Rounded(this, UiTheme.PrimarySoft, 22);
        seg.SetPadding(Dp(4), Dp(4), Dp(4), Dp(4));
        _dTabChart = SegmentTab(T("Diagramm"), () => ShowDetailView(map: false));
        _dTabMap = SegmentTab(T("Karte"), () => ShowDetailView(map: true));
        seg.AddView(_dTabChart, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        seg.AddView(_dTabMap, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        page.AddView(seg);

        // Diagramm
        _dChartBox = UiTheme.Card(this);
        _spParamA = new Spinner(this);
        _spParamB = new Spinner(this);
        _spParamA.ItemSelected += (_, _) => RenderChart();
        _spParamB.ItemSelected += (_, _) => RenderChart();
        _dChartBox.AddView(LabeledRow(T("Parameter 1"), _spParamA));
        _dChartBox.AddView(LabeledRow(T("Parameter 2"), _spParamB));

        var xRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        xRow.SetGravity(GravityFlags.CenterVertical);
        var xl = UiTheme.Text(this, 14, UiTheme.TextPrimary);
        xl.Text = T("X-Achse");
        xRow.AddView(xl, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        var xSeg = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        xSeg.Background = UiTheme.Rounded(this, UiTheme.PrimarySoft, 18);
        xSeg.SetPadding(Dp(3), Dp(3), Dp(3), Dp(3));
        _xTime = SegmentTab(T("Zeit"), () => { _xAxis = LineChartView.XAxis.Time; RenderChart(); });
        _xDist = SegmentTab(T("Distanz"), () => { _xAxis = LineChartView.XAxis.Distance; RenderChart(); });
        xSeg.AddView(_xTime, new LinearLayout.LayoutParams(Dp(85), ViewGroup.LayoutParams.WrapContent));
        xSeg.AddView(_xDist, new LinearLayout.LayoutParams(Dp(85), ViewGroup.LayoutParams.WrapContent));
        xRow.AddView(xSeg);
        xRow.SetPadding(0, Dp(6), 0, Dp(8));
        _dChartBox.AddView(xRow);

        _chart = new LineChartView(this);
        _dChartBox.AddView(_chart);
        page.AddView(_dChartBox, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(10)
        });

        // Karte (wird beim ersten Anzeigen erzeugt)
        _dMapBox = UiTheme.Card(this);
        _dMapBox.Visibility = ViewStates.Gone;
        _spMapColor = MakeSpinner([]);
        _spMapColor.ItemSelected += (_, e) =>
        {
            if (e.Position < 0 || e.Position >= _mapOptions.Count) return;
            var key = _mapOptions[e.Position].Key;
            if (key == _mapColorKey) return;
            _mapColorKey = key;
            RenderMap();
        };
        _dMapBox.AddView(LabeledRow(T("Färbung nach"), _spMapColor));
        var widths = TrackMapView.LineWidths;
        var spWidth = MakeSpinner(widths.Select(w => T(w.Label)));
        int wi = Array.FindIndex(widths, w => Math.Abs(w.Width - AppSession.MapLineWidth) < 0.01);
        spWidth.SetSelection(wi >= 0 ? wi : Array.FindIndex(widths, w => w.Width == TrackMapView.DefaultLineWidth));
        spWidth.ItemSelected += (_, e) =>
        {
            if (e.Position < 0 || Math.Abs(widths[e.Position].Width - AppSession.MapLineWidth) < 0.01) return;
            AppSession.MapLineWidth = widths[e.Position].Width;
            AppSession.SaveSettings(this);
            RenderMap();
        };
        _dMapBox.AddView(LabeledRow(T("Linienbreite"), spWidth));
        var legend = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        legend.SetGravity(GravityFlags.CenterVertical);
        _mapLegendMin = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        legend.AddView(_mapLegendMin);
        _mapLegendBar = new View(this) { Background = SpeedGradient() };
        legend.AddView(_mapLegendBar, new LinearLayout.LayoutParams(0, Dp(10), 1));
        _mapLegendMax = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        legend.AddView(_mapLegendMax);
        legend.SetPadding(0, Dp(10), 0, 0);
        _dMapBox.AddView(legend);
        _dMapBox.AddView(BuildMapExportControls());
        page.AddView(_dMapBox, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(10)
        });

        return page;
    }

    private TextView SegmentTab(string label, Action onClick)
    {
        var t = UiTheme.Text(this, 14, UiTheme.Primary, bold: true);
        t.Text = label;
        t.Gravity = GravityFlags.Center;
        t.SetPadding(0, Dp(7), 0, Dp(7));
        t.Click += (_, _) => onClick();
        return t;
    }

    private void SetSegment(TextView tab, bool selected)
    {
        tab.Background = selected ? UiTheme.Rounded(this, UiTheme.Primary, 18) : null;
        tab.SetTextColor(selected ? UiTheme.OnPrimary : UiTheme.Primary);
    }

    private GradientDrawable SpeedGradient(ColorRange? range = null)
    {
        var r = range ?? new ColorRange(0, 1);
        var colors = Enumerable.Range(0, 9)
            .Select(i => r.Min + (r.Max - r.Min) * i / 8.0)
            .Select(v => r.Color(v))
            .Select(c => (int)Color.Rgb(c.R, c.G, c.B))
            .ToArray();
        var g = new GradientDrawable(GradientDrawable.Orientation.LeftRight!, colors);
        g.SetCornerRadius(Dp(5));
        g.SetStroke(Dp(1), UiTheme.Outline);
        return g;
    }

    private void OpenTrip(string id)
    {
        var store = AppSession.Store(this);
        var meta = store.TryLoadMeta(id);
        if (meta is null) return;
        _detail = meta;
        _detailSamples = [];
        RenderDetailMeta();
        ShowPage(Page.TripDetail);
        ShowDetailView(map: false);

        Task.Run(() =>
        {
            var samples = store.LoadSamples(id);
            RunOnUiThread(() =>
            {
                if (_detail?.Id != id) return;
                _detailSamples = samples;
                // Metadaten aus den Daten nachrechnen (z. B. falls die App während der Fahrt abgestürzt ist)
                if (meta.EndUtc is null || meta.SampleCount != samples.Count)
                {
                    var fixedMeta = RecordingStats.Recompute(meta, samples);
                    fixedMeta.EndUtc ??= fixedMeta.LastSampleUtc;
                    store.SaveMeta(fixedMeta);
                    _detail = fixedMeta;
                    RenderDetailMeta();
                }
                FillChartChoices();
                RenderChart();
                if (_dMapBox.Visibility == ViewStates.Visible) RenderMap();
            });

            // Start-/Zielort nachtragen, falls noch nicht ermittelt (z. B. damals ohne Netz)
            if ((meta.StartPlace is null || meta.EndPlace is null) && meta.SampleCount >= AppSession.MinSamplesToKeep
                && PlaceLookup.FillPlaces(ApplicationContext!, store, id))
            {
                RunOnUiThread(() =>
                {
                    if (_detail?.Id != id) return;
                    var updated = store.TryLoadMeta(id);
                    if (updated is null) return;
                    _detail.StartPlace = updated.StartPlace;
                    _detail.EndPlace = updated.EndPlace;
                    RenderDetailMeta();
                });
            }
        });
    }

    /// <summary>Nebenzeile zur Distanz: woher die Strecke stammt und was die andere Quelle sagt.</summary>
    private static string DistanceSubline(RecordingMeta m)
    {
        if (m.DistanceFromOdometer)
            return m.DistanceKm < 0.05
                ? T("laut km-Stand · kein GPS")
                : Tf("laut km-Stand · GPS {0:F1} km", m.DistanceKm);
        return m.OdometerDistanceKm is double od ? Tf("laut km-Stand {0:F0} km", od) : T("per GPS");
    }

    private void RenderDetailMeta()
    {
        if (_detail is not { } m) return;
        _dName.Text = m.Name;
        var start = m.StartUtc.ToLocalTime();
        var end = (m.EndUtc ?? m.LastSampleUtc ?? m.StartUtc).ToLocalTime();
        _dDate.Text = $"{DateTimeText(start)} – {end:HH:mm}";
        _dPlaces.Text = m.StartPlace is null && m.EndPlace is null ? "" : Tf("Von {0}\nnach {1}", m.StartPlace ?? "?", m.EndPlace ?? "?");
        _dPlaces.Visibility = _dPlaces.Text!.Length > 0 ? ViewStates.Visible : ViewStates.Gone;

        _dDuration.SetValue(FormatDuration(m.Duration));
        _dDistance.SetValue(m.EffectiveDistanceKm.ToString("F1"), DistanceSubline(m));
        _dSoc.SetValue(m.SocStart is double a && m.SocEnd is double b ? $"{a:F0} → {b:F0}" : null,
                       m.SocStart is double a2 && m.SocEnd is double b2 ? $"Δ {a2 - b2:F1} %" : null);
        _dMaxSpeed.SetValue(m.MaxSpeedKmh is double v ? v.ToString("F0") : null);
        _dEnergy.SetValue(m.SampleCount > 1 ? m.NetEnergyKWh.ToString("F2") : null,
                          Tf("entnommen {0:F2} · rekuperiert {1:F2}", m.EnergyUsedKWh, m.EnergyRecoveredKWh));
        _dConsumption.SetValue(m.ConsumptionKWhPer100Km is double c ? c.ToString("F1") : null);
        _dPoints.SetValue(m.SampleCount.ToString(), Tf("alle {0} s", m.IntervalSeconds)
            + (m.SamplesWithoutVehicle > 0 ? Tf(" · {0} ohne Akku-Daten", m.SamplesWithoutVehicle) : ""),
            m.SamplesWithoutVehicle > 0 ? UiTheme.Warn : null);
        _dOdo.SetValue(m.OdometerEndKm is double oe ? oe.ToString("F0") : null,
                       m.OdometerStartKm is double os ? Tf("Start {0:F0} km", os) : null);
    }

    private void ShowDetailView(bool map)
    {
        SetSegment(_dTabChart, !map);
        SetSegment(_dTabMap, map);
        _dChartBox.Visibility = map ? ViewStates.Gone : ViewStates.Visible;
        _dMapBox.Visibility = map ? ViewStates.Visible : ViewStates.Gone;
        if (map) RenderMap();
        else RenderChart();
    }

    private void FillChartChoices()
    {
        int total = Math.Max(1, _detailSamples.Count);
        var counts = RecordChannels.All
            .Where(c => c.Chartable && c.Group != ChannelGroup.Gps || c.Key is RecordChannels.GpsSpeed or RecordChannels.GpsAlt)
            .Select(c => (Channel: c, Count: _detailSamples.Count(s => s[c.Key].HasValue)))
            .Where(x => x.Count > 0)
            .ToList();
        _chartChannels = counts.Select(x => x.Channel).ToList();

        // Lückenhafte Parameter kennzeichnen, damit ein fast leeres Diagramm nicht wie ein Fehler aussieht
        var labels = counts.Select(x => x.Count * 2 < total
            ? Tf("{0} – nur {1} %", x.Channel.Display, Math.Max(1, (int)Math.Round(100.0 * x.Count / total)))
            : x.Channel.Display).ToList();
        var a = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem, labels);
        a.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        _spParamA.Adapter = a;
        var b = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem, new[] { T("— keiner —") }.Concat(labels).ToList());
        b.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        _spParamB.Adapter = b;

        // Vorauswahl: Geschwindigkeit (OBD, sonst GPS – je nachdem, was mehr Werte hat) + Batterieleistung
        int Count(string key) => counts.FirstOrDefault(x => x.Channel.Key == key).Count;
        int Idx(string key) => _chartChannels.FindIndex(c => c.Key == key);
        int ia = Count(RecordChannels.Speed) * 2 >= total || Count(RecordChannels.Speed) >= Count(RecordChannels.GpsSpeed)
            ? Idx(RecordChannels.Speed) : -1;
        if (ia < 0) ia = Count(RecordChannels.GpsSpeed) > 0 ? Idx(RecordChannels.GpsSpeed) : -1;
        if (ia < 0) ia = Idx(RecordChannels.Speed);
        if (ia < 0) ia = Idx(RecordChannels.Soc);
        if (ia < 0 && counts.Count > 0) ia = _chartChannels.IndexOf(counts.MaxBy(x => x.Count).Channel);
        _spParamA.SetSelection(Math.Max(0, ia));
        int ib = Idx(RecordChannels.PackKw);
        _spParamB.SetSelection(ib >= 0 ? ib + 1 : 0);
    }

    private void RenderChart()
    {
        if (_chart is null) return;
        SetSegment(_xTime, _xAxis == LineChartView.XAxis.Time);
        SetSegment(_xDist, _xAxis == LineChartView.XAxis.Distance);
        RecordChannel? a = _spParamA.SelectedItemPosition is int pa && pa >= 0 && pa < _chartChannels.Count ? _chartChannels[pa] : null;
        RecordChannel? b = _spParamB.SelectedItemPosition is int pb && pb > 0 && pb - 1 < _chartChannels.Count ? _chartChannels[pb - 1] : null;
        if (b == a) b = null;
        _chart.SetData(_detailSamples, a, b, _xAxis);
    }

    private void RenderMap()
    {
        if (_map is null)
        {
            try
            {
                _map = new TrackMapView(this);
                _dMapBox.AddView(_map, 0, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(420)));
            }
            catch (Exception ex)
            {
                SetStatus(T("Karte konnte nicht geladen werden: ") + ex.Message);
                return;
            }
        }
        // Auswahl: nur Werte, die in dieser Aufzeichnung genug Abstufungen haben
        var options = TrackColoring.Available(_detailSamples);
        if (!options.Select(o => o.Key).SequenceEqual(_mapOptions.Select(o => o.Key)))
        {
            _mapOptions = options;
            var adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem,
                options.Select(o =>
                {
                    // wie im Diagramm: lückenhafte Werte kennzeichnen
                    double cov = TrackColoring.Coverage(_detailSamples, o);
                    return cov < 0.5 && o.Key != "consumption" ? Tf("{0} – nur {1} %", o, Math.Max(1, (int)Math.Round(cov * 100))) : o.ToString();
                }).ToList());
            adapter.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
            _spMapColor.Adapter = adapter;
        }
        int sel = Math.Max(0, _mapOptions.FindIndex(o => o.Key == _mapColorKey));
        var option = _mapOptions[sel];
        _mapColorKey = option.Key;
        if (_spMapColor.SelectedItemPosition != sel) _spMapColor.SetSelection(sel);

        _map.SetTrack(_detailSamples, option, AppSession.MapLineWidth);
        bool hasGps = _detailSamples.Any(s => s[RecordChannels.Lat].HasValue);
        var range = _map.Scale;
        string fmt = "F" + option.Decimals;
        string unit = option.Unit.Length > 0 ? " " + option.Unit : "";
        _mapLegendMin.Text = hasGps ? $"{range.Min.ToString(fmt)}{unit} " : "";
        _mapLegendMax.Text = hasGps ? $" {range.Max.ToString(fmt)}{unit}" : T("  keine GPS-Daten");
        _mapLegendBar.Background = SpeedGradient(range);
        _mapLegendBar.Visibility = hasGps ? ViewStates.Visible : ViewStates.Invisible;
    }

    // ---------------------------------------------------------------- Umbenennen, Löschen, Export

    private void RenameTrip()
    {
        if (_detail is not { } m) return;
        var input = new EditText(this) { Text = m.Name };
        input.SetSingleLine(true);
        input.SetSelectAllOnFocus(true);
        var box = new FrameLayout(this);
        box.SetPadding(Dp(20), Dp(8), Dp(20), 0);
        box.AddView(input);
        new AlertDialog.Builder(this)
            .SetTitle(T("Fahrt umbenennen"))!
            .SetView(box)!
            .SetPositiveButton(T("Speichern"), (_, _) =>
            {
                AppSession.Store(this).Rename(m.Id, input.Text ?? "");
                _detail = AppSession.Store(this).TryLoadMeta(m.Id) ?? m;
                RenderDetailMeta();
            })!
            .SetNegativeButton(T("Abbrechen"), (_, _) => { })!
            .Show();
    }

    private void DeleteTrip()
    {
        if (_detail is not { } m) return;
        new AlertDialog.Builder(this)
            .SetTitle(T("Fahrt löschen?"))!
            .SetMessage(Tf("„{0}“ wird endgültig gelöscht.", m.Name))!
            .SetPositiveButton(T("Löschen"), (_, _) =>
            {
                AppSession.Store(this).Delete(m.Id);
                _detail = null;
                ShowPage(Page.Trips);
            })!
            .SetNegativeButton(T("Abbrechen"), (_, _) => { })!
            .Show();
    }

    private string? ExportCurrent()
    {
        if (_detail is not { } m) return null;
        try
        {
            var dir = CsvShareProvider.ExportDirectory(this);
            if (Directory.Exists(dir)) // alte Exporte aufräumen
                foreach (var f in Directory.GetFiles(dir)) File.Delete(f);
            return AppSession.Store(this).ExportCsv(m.Id, dir, AppSession.CsvExcelGerman);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(T("Export fehlgeschlagen: ") + ex.Message);
            return null;
        }
    }

    private void ShareCsv()
    {
        if (ExportCurrent() is not { } path) return;
        var uri = CsvShareProvider.UriFor(System.IO.Path.GetFileName(path));
        var send = new Intent(Intent.ActionSend);
        send.SetType("text/csv");
        send.PutExtra(Intent.ExtraStream, uri);
        send.PutExtra(Intent.ExtraSubject, System.IO.Path.GetFileNameWithoutExtension(path));
        send.ClipData = ClipData.NewRawUri("", uri);
        send.AddFlags(ActivityFlags.GrantReadUriPermission);
        StartActivity(Intent.CreateChooser(send, T("CSV teilen")));
    }

    private void SaveCsvAs()
    {
        if (ExportCurrent() is not { } path) return;
        _pendingSaveCsv = path;
        var i = new Intent(Intent.ActionCreateDocument);
        i.AddCategory(Intent.CategoryOpenable);
        i.SetType("text/csv");
        i.PutExtra(Intent.ExtraTitle, System.IO.Path.GetFileName(path));
        StartActivityForResult(i, SaveCsvRequestCode);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == SaveImageRequestCode)
        {
            OnSaveImageResult(resultCode, data);
            return;
        }
        if (requestCode == SaveVideoRequestCode)
        {
            OnSaveVideoResult(resultCode, data);
            return;
        }
        if (requestCode != SaveCsvRequestCode || resultCode != Result.Ok || data?.Data is not { } uri || _pendingSaveCsv is null)
            return;
        try
        {
            using var output = ContentResolver!.OpenOutputStream(uri, "wt")!;
            using var input = File.OpenRead(_pendingSaveCsv);
            input.CopyTo(output);
            SetStatus(T("CSV gespeichert"));
        }
        catch (Exception ex)
        {
            SetStatus(T("Speichern fehlgeschlagen: ") + ex.Message);
        }
        _pendingSaveCsv = null;
    }

    // ---------------------------------------------------------------- Seitenwechsel, GNSS-Anzeige

    private void OnPageShown(Page page)
    {
        if (page == Page.Trips) StartGnssDisplay();
        else StopGnssDisplay();
        if (page == Page.Settings) RenderVersions();
        if (page == Page.Soh) { RenderSoh(); RenderCompare(); }
        if (page == Page.Sprint) { RenderSprintControls(); RenderSprints(); }
        if (page == Page.Charge) RenderCharges();
    }

    protected override void OnResume()
    {
        base.OnResume();
        AppSession.AppVisible = true;
        AppSession.ResumeReconnectIfLost(); // nach einem Abriss beim Zurückkehren sofort wieder neu verbinden
        // Fahrt lief bisher ohne GPS (im Hintergrund gestartet): jetzt, wo die App sichtbar ist, nachholen
        if (CheckSelfPermission(Android.Manifest.Permission.AccessFineLocation) == Permission.Granted)
            RecordingService.AttachLocationIfMissing(this);
        if (AppSession.AutoMode && !_autoConnectSuppressed) AppSession.StartAutoConnect();
        if (_currentPage == Page.Trips) StartGnssDisplay();
        AskAboutSmallRecording();
        _ = SohShareClient.SyncAsync(this); // sendet nur bei Einwilligung und geändertem Wert
    }

    protected override void OnPause()
    {
        AppSession.AppVisible = false;
        StopGnssDisplay();
        base.OnPause();
    }

    private void StartGnssDisplay()
    {
        if (_gnssActive || _gnss is null) return;
        if (CheckSelfPermission(Android.Manifest.Permission.AccessFineLocation) != Permission.Granted)
        {
            SetGnss(T("GNSS: Standort-Berechtigung fehlt (wird beim Start abgefragt)"), UiTheme.Outline);
            return;
        }
        try
        {
            AppSession.AcquireLocation(this);
            _gnssActive = true;
            UpdateGnss();
        }
        catch (Java.Lang.SecurityException)
        {
            SetGnss(T("GNSS: keine Berechtigung"), UiTheme.Outline);
        }
    }

    private void StopGnssDisplay()
    {
        if (!_gnssActive) return;
        _gnssActive = false;
        _ui.RemoveCallbacksAndMessages(null);
        AppSession.ReleaseLocation();
    }

    private void UpdateGnss()
    {
        if (!_gnssActive) return;
        var loc = AppSession.Location;
        if (loc is null) SetGnss(T("GNSS: –"), UiTheme.Outline);
        else if (!loc.GpsEnabled) SetGnss(T("GNSS: Standort ist am Handy ausgeschaltet"), UiTheme.Bad);
        else
        {
            string sats = loc.SatellitesVisible > 0 ? Tf(" · {0} von {1} Satelliten", loc.SatellitesUsed, loc.SatellitesVisible) : "";
            if (loc.Latest is not { } fix || (DateTime.UtcNow - fix.TimeUtc).TotalSeconds > 10)
                SetGnss(Tf("GNSS: kein Signal, suche …{0}", sats), UiTheme.Bad);
            else
            {
                double acc = fix.AccuracyM ?? 999;
                var (label, color) = acc <= 10 ? (T("gut"), UiTheme.Good) : acc <= 25 ? (T("mittel"), UiTheme.Warn) : (T("schwach"), UiTheme.Bad);
                SetGnss(Tf("GNSS: {0} · ±{1:F0} m{2}", label, acc, sats), color);
            }
        }
        _ui.PostDelayed(UpdateGnss, 1000);
    }

    private void SetGnss(string text, Android.Graphics.Color color)
    {
        _gnss.Text = text;
        _gnssDot.Background = UiTheme.Rounded(this, color, 6);
    }

    // ---------------------------------------------------------------- Kurze Aufzeichnungen

    private void OnRecordingFinished(RecordingMeta m) => RunOnUiThread(AskAboutSmallRecording);

    /// <summary>Weniger als 3 Messpunkte: fragen, ob die Aufzeichnung behalten werden soll.</summary>
    private void AskAboutSmallRecording()
    {
        if (AppSession.PendingSmallRecordingId is not { } id || IsFinishing || _askingSmall) return;
        var store = AppSession.Store(this);
        var m = store.TryLoadMeta(id);
        if (m is null) { AppSession.PendingSmallRecordingId = null; return; }

        _askingSmall = true;
        new AlertDialog.Builder(this)
            .SetTitle(T("Kurze Aufzeichnung"))!
            .SetMessage((m.SampleCount == 1 ? Tf("„{0}“ enthält nur 1 Messpunkt. Behalten oder löschen?", m.Name) : Tf("„{0}“ enthält nur {1} Messpunkte. Behalten oder löschen?", m.Name, m.SampleCount)))!
            .SetCancelable(false)!
            .SetPositiveButton(T("Behalten"), (_, _) =>
            {
                AppSession.PendingSmallRecordingId = null;
                _askingSmall = false;
                _ = Task.Run(() => PlaceLookup.FillPlaces(ApplicationContext!, store, id));
            })!
            .SetNegativeButton(T("Löschen"), (_, _) =>
            {
                AppSession.PendingSmallRecordingId = null;
                _askingSmall = false;
                store.Delete(id);
                RefreshTripList();
            })!
            .Show();
    }

    private bool _askingSmall;

    // ---------------------------------------------------------------- Zurück-Taste

    private BackCallback? _backCallback;

    /// <summary>In den Fahrt-Details führt „Zurück“ zur Liste statt aus der App.</summary>
    private void UpdateBackHandling()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return; // ältere Versionen: OnBackPressed
        bool want = _currentPage == Page.TripDetail;
        if (want && _backCallback is null)
        {
            _backCallback = new BackCallback(() => ShowPage(Page.Trips));
            OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, _backCallback);
        }
        else if (!want && _backCallback is not null)
        {
            OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(_backCallback);
            _backCallback = null;
        }
    }

#pragma warning disable CS0618, CS0672, CA1422 // OnBackPressed ist ab Android 13 veraltet, wird hier nur für ältere Versionen genutzt
    public override void OnBackPressed()
    {
        if (_currentPage == Page.TripDetail) ShowPage(Page.Trips);
        else base.OnBackPressed();
    }
#pragma warning restore CS0618, CS0672, CA1422

    private sealed class BackCallback(Action onBack) : Java.Lang.Object, IOnBackInvokedCallback
    {
        public void OnBackInvoked() => onBack();
    }
}
