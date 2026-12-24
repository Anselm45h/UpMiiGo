namespace MiiBmsReader.Core;

// =====================================================================================
// Video einer Fahrt: Einstellungen, Zeitraffer und Kartenausschnitt (ohne Android, testbar)
// =====================================================================================

public enum VideoCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>Einstellungen für den Video-Export einer Fahrt.</summary>
public sealed record TripVideoOptions
{
    public const int Fps = 30;
    public const int MinSeconds = 5, MaxSeconds = 300;
    /// <summary>So viele Werte passen in allen Formaten gut lesbar in die Einblendung.</summary>
    public const int MaxValues = 6;

    /// <summary>Seitenverhältnisse (Breite : Höhe).</summary>
    public static readonly (int W, int H)[] Aspects = [(16, 9), (9, 16), (1, 1), (4, 5), (4, 3)];
    /// <summary>Auflösungen: Länge der kurzen Seite in Pixeln.</summary>
    public static readonly int[] ShortSides = [1080, 720, 480];

    /// <summary>Gesamtlänge des Videos in Sekunden (einschließlich Standbild am Ende).</summary>
    public int Seconds { get; init; } = 30;
    public (int W, int H) Aspect { get; init; } = (16, 9);
    public int ShortSide { get; init; } = 1080;
    /// <summary>Schlüssel der eingeblendeten Werte (siehe <see cref="TripVideoValues"/>).</summary>
    public IReadOnlyList<string> Values { get; init; } = ["soc", "speed"];
    public VideoCorner Corner { get; init; } = VideoCorner.TopLeft;
    public bool Legend { get; init; } = true;

    public int FrameCount => Math.Clamp(Seconds, MinSeconds, MaxSeconds) * Fps;

    /// <summary>
    /// Bildgrößen in der Reihenfolge, in der sie der Encoder versuchen soll: gewünschte Auflösung zuerst,
    /// jeweils auch auf 16 Pixel gerundet (manche Encoder verlangen das), danach die kleineren.
    /// </summary>
    public static List<(int W, int H)> SizeCandidates((int W, int H) aspect, int shortSide)
    {
        var list = new List<(int, int)>();
        foreach (var s in ShortSides.Where(s => s < shortSide).Prepend(shortSide))
            foreach (int step in new[] { 2, 16 })
            {
                double k = s / (double)Math.Min(aspect.W, aspect.H);
                var size = (Round(aspect.W * k, step), Round(aspect.H * k, step));
                if (!list.Contains(size)) list.Add(size);
            }
        return list;
    }

    private static int Round(double v, int step) => (int)Math.Round(v / step) * step;
}

/// <summary>Im Video einblendbare Werte: Uhrzeit, Fahrzeit, Strecke und alles, was auch die Karte einfärben kann.</summary>
public static class TripVideoValues
{
    public const string Clock = "clock", Elapsed = "elapsed", Distance = "distance";

    /// <summary>Auswahl für diese Aufzeichnung (SoC und Geschwindigkeit zuerst): Schlüssel + Bezeichnung.</summary>
    public static List<(string Key, string Label)> Available(IReadOnlyList<RecordSample> samples)
    {
        var opts = TrackColoring.Available(samples);
        return
        [
            .. opts.Where(o => o.Key == RecordChannels.Soc).Select(o => (o.Key, o.Name)),
            .. opts.Where(o => o.Key == "speed").Select(o => (o.Key, o.Name)),
            (Distance, Loc.T("Strecke")),
            (Elapsed, Loc.T("Fahrzeit")),
            (Clock, Loc.T("Uhrzeit")),
            .. opts.Where(o => o.Key is not ("speed" or RecordChannels.Soc)).Select(o => (o.Key, o.Name)),
        ];
    }
}

/// <summary>Messreihe, die zwischen den Messpunkten linear interpoliert. Bei langen Lücken: kein Wert.</summary>
public sealed class InterpolatedSeries
{
    private readonly double[] _t, _v;
    private readonly double _maxGap;
    private readonly bool _step;

    /// <param name="t">Zeitpunkte in Sekunden, aufsteigend.</param>
    /// <param name="maxGap">Längste Lücke in Sekunden, über die interpoliert wird (null: Standard, mind. 60 s).</param>
    /// <param name="step">Letzten Wert halten statt interpolieren (z. B. Gang).</param>
    public InterpolatedSeries(IReadOnlyList<double> t, IReadOnlyList<double> v, double? maxGap = null, bool step = false)
    {
        _t = [.. t];
        _v = [.. v];
        _step = step;
        if (maxGap is null)
        {
            var gaps = _t.Skip(1).Zip(_t, (b, a) => b - a).Order().ToList();
            // Aufzeichnung mit 1 min Intervall: übliche Abstände sind keine Lücke
            maxGap = Math.Max(60, gaps.Count > 0 ? gaps[gaps.Count / 2] * 2.5 : 0);
        }
        _maxGap = maxGap.Value;
    }

    public double? At(double t)
    {
        if (_t.Length == 0) return null;
        int i = Array.BinarySearch(_t, t);
        if (i >= 0) return _v[i];
        i = ~i; // erster Punkt nach t
        if (i == 0) return _t[0] - t <= _maxGap ? _v[0] : null;
        if (i == _t.Length) return t - _t[^1] <= _maxGap ? _v[^1] : null;
        double gap = _t[i] - _t[i - 1];
        if (gap > _maxGap) return null;
        return _step ? _v[i - 1] : _v[i - 1] + (_v[i] - _v[i - 1]) * (t - _t[i - 1]) / gap;
    }
}

/// <summary>Zeitraffer einer Fahrt: liefert zu jedem Videobild Position, Färbungswert und Anzeigewerte.</summary>
public sealed class TripTimeline
{
    private const double MaxGpsAccuracyM = 50;

    private readonly IReadOnlyList<RecordSample> _samples;
    private readonly DateTime _t0;
    private readonly InterpolatedSeries _x, _y, _km, _color;
    private readonly Dictionary<string, (MapColorOption Option, InterpolatedSeries Series)> _values = [];

    public MapColorOption Coloring { get; }
    public ColorRange Scale { get; }
    /// <summary>Brauchbare GPS-Punkte als Weltkoordinaten (Web-Mercator, 0…1).</summary>
    public IReadOnlyList<(double X, double Y)> Points { get; }
    /// <summary>Zeitpunkte der GPS-Punkte in Sekunden ab Fahrtbeginn (erster GPS-Punkt = 0).</summary>
    public IReadOnlyList<double> Times { get; }
    public double DurationSeconds => Times[^1];

    private TripTimeline(IReadOnlyList<RecordSample> samples, List<RecordSample> gps, MapColorOption coloring)
    {
        _samples = samples;
        _t0 = gps[0].TimeUtc;
        Coloring = coloring;
        Scale = TrackColoring.Range(samples, coloring);
        Points = gps.Select(s => VideoMap.World(s[RecordChannels.Lat]!.Value, s[RecordChannels.Lon]!.Value)).ToList();
        Times = gps.Select(s => (s.TimeUtc - _t0).TotalSeconds).ToList();
        // Position auch über GPS-Lücken (Tunnel) gerade verbinden, wie auf der Karte in der App
        _x = new InterpolatedSeries(Times, Points.Select(p => p.X).ToList(), double.MaxValue);
        _y = new InterpolatedSeries(Times, Points.Select(p => p.Y).ToList(), double.MaxValue);
        _color = Series(coloring);
        var km = RecordingSeries.CumulativeDistanceKm(samples);
        _km = new InterpolatedSeries(samples.Select(s => (s.TimeUtc - _t0).TotalSeconds).ToList(), km, double.MaxValue);
    }

    /// <summary>Null, wenn die Fahrt keine zwei brauchbaren GPS-Punkte hat.</summary>
    public static TripTimeline? Create(IReadOnlyList<RecordSample> samples, MapColorOption coloring, IEnumerable<string> values)
    {
        // Zeit muss streng steigen (Uhr kann während der Fahrt gestellt worden sein)
        var ordered = new List<RecordSample>(samples.Count);
        foreach (var s in samples)
            if (ordered.Count == 0 || s.TimeUtc > ordered[^1].TimeUtc) ordered.Add(s);
        var gps = ordered.Where(s => s[RecordChannels.Lat].HasValue && s[RecordChannels.Lon].HasValue
                                     && (s[RecordChannels.GpsAcc] ?? 0) <= MaxGpsAccuracyM).ToList();
        if (gps.Count < 2) return null;
        var tl = new TripTimeline(ordered, gps, coloring);
        foreach (var key in values)
            if (TrackColoring.All.FirstOrDefault(o => o.Key == key) is { } o)
                tl._values[key] = (o, tl.Series(o));
        return tl;
    }

    private InterpolatedSeries Series(MapColorOption o)
    {
        var pts = _samples.Select(s => (T: (s.TimeUtc - _t0).TotalSeconds, V: o.Value(s))).Where(p => p.V.HasValue).ToList();
        return new InterpolatedSeries(pts.Select(p => p.T).ToList(), pts.Select(p => p.V!.Value).ToList(),
                                      step: o.Key == RecordChannels.Gear);
    }

    /// <summary>Bilder am Ende, in denen der fertige Track steht: 1,5 s, höchstens 10 % des Videos.</summary>
    public static int HoldFrames(int frames) => Math.Min(TripVideoOptions.Fps * 3 / 2, frames / 10);

    /// <summary>Fahrtzeit (Sekunden) zum Videobild <paramref name="frame"/>.</summary>
    public double TimeAt(int frame, int frames)
    {
        int moving = frames - HoldFrames(frames);
        return moving <= 1 ? DurationSeconds : DurationSeconds * Math.Min(1, frame / (double)(moving - 1));
    }

    public (double X, double Y) PositionAt(double t) => (_x.At(t)!.Value, _y.At(t)!.Value);
    public double? ColorValueAt(double t) => _color.At(t);

    /// <summary>Bezeichnung und formatierter Wert für die Einblendung, null bei unbekanntem Schlüssel.</summary>
    public (string Label, string Value)? ValueAt(string key, double t)
    {
        var c = Loc.Culture;
        switch (key)
        {
            case TripVideoValues.Clock:
                return (Loc.T("Uhrzeit"), _t0.AddSeconds(t).ToLocalTime().ToString("HH:mm", c));
            case TripVideoValues.Elapsed:
                var d = TimeSpan.FromSeconds(t);
                return (Loc.T("Fahrzeit"), $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}");
            case TripVideoValues.Distance:
                return (Loc.T("Strecke"), (_km.At(t) ?? 0).ToString("0.0", c) + " km");
        }
        if (!_values.TryGetValue(key, out var v)) return null;
        var unit = v.Option.Unit.Length > 0 ? " " + v.Option.Unit : "";
        // Rundung kann "-0" liefern
        var text = v.Series.At(t) is { } x ? (Math.Round(x, v.Option.Decimals) + 0.0).ToString("F" + v.Option.Decimals, c) + unit : "–";
        return (v.Option.Name, text);
    }
}

/// <summary>Eine Kartenkachel und ihr Platz im Bild (Pixel).</summary>
public readonly record struct TilePlacement(int Z, int X, int Y, double Left, double Top, double Size);

/// <summary>Fester Kartenausschnitt (Web-Mercator) für ein Bild von Width × Height Pixeln.</summary>
public sealed class VideoMap
{
    private const int TileSize = 256;
    public const int MaxTileZoom = 18;
    /// <summary>Kacheln werden 1,25- bis 2,5-fach vergrößert, damit Ortsnamen im Video lesbar sind.</summary>
    private const double MinMagnification = 1.25;

    public int Width { get; }
    public int Height { get; }
    /// <summary>Pixel pro Welt-Einheit (ganze Welt = 1).</summary>
    public double Scale { get; }
    private readonly double _left, _top; // Weltkoordinate der linken oberen Ecke

    private VideoMap(int width, int height, double scale, double left, double top)
        => (Width, Height, Scale, _left, _top) = (width, height, scale, left, top);

    /// <summary>Geografische Koordinate → Web-Mercator (0…1, Ursprung links oben).</summary>
    public static (double X, double Y) World(double lat, double lon)
    {
        double s = Math.Sin(Math.Clamp(lat, -85.05, 85.05) * Math.PI / 180);
        return ((lon + 180) / 360, 0.5 - Math.Log((1 + s) / (1 - s)) / (4 * Math.PI));
    }

    public (float X, float Y) ToPixel(double x, double y) =>
        ((float)((x - _left) * Scale), (float)((y - _top) * Scale));

    /// <summary>
    /// Ausschnitt, in den die ganze Strecke passt. Würde die Werte-Einblendung (panelW × panelH in der Ecke
    /// <paramref name="corner"/>) den Track verdecken, rückt die Strecke daneben oder darunter/darüber –
    /// je nachdem, wo sie größer bleibt.
    /// </summary>
    public static VideoMap Fit(IReadOnlyList<(double X, double Y)> pts, int width, int height, double pad,
                               double panelW = 0, double panelH = 0, VideoCorner corner = VideoCorner.TopLeft)
    {
        double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X), minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
        double cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;

        VideoMap Make(double l, double t, double r, double b)
        {
            double w = Math.Max(1, r - l - 2 * pad), h = Math.Max(1, b - t - 2 * pad);
            // sehr kurze Strecken nicht beliebig stark vergrößern
            double scale = Math.Min(MaxScale, Math.Min(w / Math.Max(maxX - minX, 1e-12), h / Math.Max(maxY - minY, 1e-12)));
            return new VideoMap(width, height, scale, cx - (l + r) / 2 / scale, cy - (t + b) / 2 / scale);
        }

        var full = Make(0, 0, width, height);
        if (panelW <= 0 || panelH <= 0) return full;

        bool left = corner is VideoCorner.TopLeft or VideoCorner.BottomLeft;
        bool top = corner is VideoCorner.TopLeft or VideoCorner.TopRight;
        double px0 = left ? 0 : width - panelW, py0 = top ? 0 : height - panelH;
        bool Free(VideoMap m)
        {
            // Teilstücke fein genug abtasten: höchstens 8 Pixel Abstand
            for (int i = 0; i < pts.Count; i++)
            {
                var b = m.ToPixel(pts[i].X, pts[i].Y);
                var a = i == 0 ? b : m.ToPixel(pts[i - 1].X, pts[i - 1].Y);
                int n = 1 + (int)(Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y)) / 8);
                for (int k = 1; k <= n; k++)
                {
                    double x = a.X + (b.X - a.X) * (double)k / n, y = a.Y + (b.Y - a.Y) * (double)k / n;
                    if (x > px0 - pad / 2 && x < px0 + panelW + pad / 2 && y > py0 - pad / 2 && y < py0 + panelH + pad / 2) return false;
                }
            }
            return true;
        }
        if (Free(full)) return full;
        var beside = left ? Make(panelW, 0, width, height) : Make(0, 0, width - panelW, height);
        var below = top ? Make(0, panelH, width, height) : Make(0, 0, width, height - panelH);
        return beside.Scale >= below.Scale ? beside : below;
    }

    private static readonly double MaxScale = TileSize * Math.Pow(2, 17);

    /// <summary>Alle Kacheln, die der Ausschnitt braucht.</summary>
    public List<TilePlacement> Tiles()
    {
        int z = Math.Clamp((int)Math.Floor(Math.Log2(Scale / (TileSize * MinMagnification))), 0, MaxTileZoom);
        int n = 1 << z;
        double size = Scale / n;
        var list = new List<TilePlacement>();
        int y0 = Math.Max(0, (int)Math.Floor(_top * n)), y1 = Math.Min(n - 1, (int)Math.Floor((_top + Height / Scale) * n));
        int x0 = (int)Math.Floor(_left * n), x1 = (int)Math.Floor((_left + Width / Scale) * n);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                list.Add(new TilePlacement(z, ((x % n) + n) % n, y, x * size - _left * Scale, y * size - _top * Scale, size));
        return list;
    }
}
