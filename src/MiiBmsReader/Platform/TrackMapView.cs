using Android.Content;
using Android.Views;
using Mapsui;
using Mapsui.Layers;
using Mapsui.Nts;
using Mapsui.Projections;
using Mapsui.Styles;
using Mapsui.Tiling;
using Mapsui.UI.Android;
using MiiBmsReader.Core;
using NetTopologySuite.Geometries;

namespace MiiBmsReader.Platform;

/// <summary>
/// OpenStreetMap-Karte (Mapsui) mit dem Track einer Aufzeichnung.
/// Jedes Teilstück wird nach einem wählbaren Wert eingefärbt (Standard: Geschwindigkeit),
/// weiß → grün → gelb → rot, negative Werte blau.
/// Darunter liegt eine dunkle Kontur, damit helle Abschnitte auf der Karte sichtbar bleiben.
/// </summary>
public class TrackMapView : FrameLayout
{
    /// <summary>Kennung gegenüber dem OSM-Kachelserver (Pflicht laut Kachelrichtlinie).</summary>
    public const string TileUserAgent = "UpMiiGo/1.0 (private Android app)";

    private readonly MapControl _mapControl;
    private MRect? _extent;

    public TrackMapView(Context ctx) : base(ctx)
    {
        _mapControl = new MapControl(ctx, null!);
        AddView(_mapControl, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        // Mapsui blendet in Debug-Builds Log-Zeilen und FPS-Statistik ein – die gehören weder in die
        // Ansicht noch ins exportierte Bild.
        Mapsui.Widgets.InfoWidgets.LoggingWidget.ShowLoggingInMap = Mapsui.Widgets.ActiveMode.No;
        var map = new Mapsui.Map();
        HideDebugWidgets(map);
        map.Layers.Add(OpenStreetMap.CreateTileLayer(TileUserAgent));
        _mapControl.Map = map;
    }

    /// <summary>Wertebereich der aktuellen Skala (für die Legende).</summary>
    public ColorRange Scale { get; private set; }

    /// <summary>Wählbare Linienbreiten (dp) für den Track: Bezeichnung + Breite.</summary>
    public static readonly (string Label, double Width)[] LineWidths =
        [("Sehr dünn", 1.5), ("Dünn", 2.5), ("Mittel", 3.5), ("Breit", 4.5), ("Sehr breit", 6)];
    public const double DefaultLineWidth = 2.5;

    public void SetTrack(IReadOnlyList<RecordSample> samples, MapColorOption? coloring = null, double lineWidth = DefaultLineWidth)
    {
        coloring ??= TrackColoring.All[0];
        Scale = TrackColoring.Range(samples, coloring);
        var map = _mapControl.Map!;
        foreach (var old in map.Layers.Where(l => l.Name is "Track" or "TrackOutline" or "Marks").ToList())
            map.Layers.Remove(old);

        var pts = samples
            .Where(s => s[RecordChannels.Lat].HasValue && s[RecordChannels.Lon].HasValue
                        && (s[RecordChannels.GpsAcc] ?? 0) <= 50)
            .Select(s =>
            {
                var (x, y) = SphericalMercator.FromLonLat(s[RecordChannels.Lon]!.Value, s[RecordChannels.Lat]!.Value);
                return (X: x, Y: y, Value: coloring.Value(s));
            })
            .ToList();

        _extent = null;
        if (pts.Count == 0) return;


        // Kontur unter dem farbigen Track
        if (pts.Count >= 2)
        {
            var all = new LineString(pts.Select(p => new Coordinate(p.X, p.Y)).ToArray());
            map.Layers.Add(new MemoryLayer("TrackOutline")
            {
                Features = [new GeometryFeature(all)],
                Style = new VectorStyle { Line = new Pen(Mapsui.Styles.Color.FromArgb(160, 40, 40, 40), lineWidth + Math.Max(1.5, lineWidth * 0.55)) { PenStrokeCap = PenStrokeCap.Round } },
            });

            var segs = new List<IFeature>(pts.Count);
            for (int i = 1; i < pts.Count; i++)
            {
                var a = pts[i - 1];
                var b = pts[i];
                double? v = a.Value is { } va && b.Value is { } vb ? (va + vb) / 2 : a.Value ?? b.Value;
                var (r, g, bl) = v is { } vv ? Scale.Color(vv) : ((byte)150, (byte)150, (byte)150); // grau = kein Wert
                var f = new GeometryFeature(new LineString([new Coordinate(a.X, a.Y), new Coordinate(b.X, b.Y)]));
                f.Styles.Add(new VectorStyle { Line = new Pen(Mapsui.Styles.Color.FromArgb(255, r, g, bl), lineWidth) { PenStrokeCap = PenStrokeCap.Round } });
                segs.Add(f);
            }
            map.Layers.Add(new MemoryLayer("Track") { Features = segs, Style = null });
        }

        // Start (blau) und Ziel (dunkel)
        var start = new GeometryFeature(new NetTopologySuite.Geometries.Point(pts[0].X, pts[0].Y));
        start.Styles.Add(Dot(Mapsui.Styles.Color.FromArgb(255, 0x15, 0x65, 0xC0)));
        var end = new GeometryFeature(new NetTopologySuite.Geometries.Point(pts[^1].X, pts[^1].Y));
        end.Styles.Add(Dot(Mapsui.Styles.Color.FromArgb(255, 0x1A, 0x24, 0x33)));
        map.Layers.Add(new MemoryLayer("Marks") { Features = [start, end], Style = null });

        double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X), minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
        double pad = Math.Max(Math.Max(maxX - minX, maxY - minY) * 0.1, 200);
        _extent = new MRect(minX - pad, minY - pad, maxX + pad, maxY + pad);
        ZoomToTrack();
    }

    /// <summary>
    /// Rendert die Karte so, wie sie gerade zu sehen ist, als Bitmap (Pixelgröße der Ansicht).
    /// Nutzt die bereits geladenen Kacheln; fehlende Kacheln bleiben leer.
    /// </summary>
    public Android.Graphics.Bitmap? RenderBitmap()
    {
        var map = _mapControl.Map;
        if (map is null || Width == 0 || Height == 0) return null;
        float density = Resources!.DisplayMetrics!.Density;
        using var stream = new Mapsui.Rendering.Skia.MapRenderer()
            .RenderToBitmapStream(map, density);
        if (stream is null) return null;
        var bytes = stream.ToArray();
        return Android.Graphics.BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length);
    }

    private static void HideDebugWidgets(Mapsui.Map map)
    {
        foreach (var w in map.Widgets)
            if (w is Mapsui.Widgets.InfoWidgets.LoggingWidget or Mapsui.Widgets.InfoWidgets.PerformanceWidget)
                w.Enabled = false;
    }

    private static SymbolStyle Dot(Mapsui.Styles.Color c) => new()
    {
        SymbolScale = 0.45,
        Fill = new Mapsui.Styles.Brush(c),
        Outline = new Pen(Mapsui.Styles.Color.White, 3),
    };

    private void ZoomToTrack()
    {
        if (_extent is null) return;
        if (Width == 0 || Height == 0) { Post(ZoomToTrack); return; } // nach dem Layout erneut
        _mapControl.Map!.Navigator.ZoomToBox(_extent, MBoxFit.Fit);
        _mapControl.ForceUpdate();
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        if (oldw == 0 && w > 0) Post(ZoomToTrack);
    }

    /// <summary>Die umgebende ScrollView soll Wisch-Gesten der Karte nicht abfangen.</summary>
    public override bool DispatchTouchEvent(MotionEvent? e)
    {
        Parent?.RequestDisallowInterceptTouchEvent(true);
        return base.DispatchTouchEvent(e);
    }
}
