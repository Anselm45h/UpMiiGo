using MiiBmsReader.Core;
using SkiaSharp;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>
/// Zeichnet die Einzelbilder des Fahrt-Videos: Karte mit wachsendem Trail, Werte in einer Ecke, Quellenangabe.
/// Karte und fertiger Teil des Trails liegen in einem Bild, pro Videobild kommt nur das neue Stück dazu.
/// Nur SkiaSharp, keine Android-Klassen.
/// </summary>
public sealed class TripVideoRenderer : IDisposable
{
    private readonly TripTimeline _tl;
    private readonly TripVideoOptions _opt;
    private readonly int _frames;
    private readonly float _u;            // Maßstab: 1/400 der kurzen Bildseite, wie beim Kartenbild
    private readonly float _line, _outline;
    private readonly SKBitmap _base;
    private readonly SKCanvas _canvas;
    private readonly List<(SKPoint A, SKPoint B, SKColor Color)> _pieces = [];
    private readonly SKTypeface _regular = SKTypeface.FromFamilyName("sans-serif") ?? SKTypeface.Default;
    private readonly SKTypeface _bold = SKTypeface.FromFamilyName("sans-serif", SKFontStyle.Bold) ?? SKTypeface.Default;
    private readonly SKFont _labelFont, _valueFont, _smallFont;
    private readonly List<string> _keys;
    private readonly SKRect _panel;
    private readonly float _labelW, _rowH, _pad;
    private double _drawnT;
    private int _vertex = 1;              // nächster GPS-Punkt, der noch nicht gezeichnet ist

    private static readonly SKColor Text = new(0x1A, 0x24, 0x33), TextSoft = new(0x60, 0x6F, 0x80),
                                    Panel = new(255, 255, 255, 225), StartDot = new(0x15, 0x65, 0xC0);

    public int Width { get; }
    public int Height { get; }
    public VideoMap Map { get; }

    /// <param name="lineWidth">Linienbreite wie in der Kartenansicht (dp).</param>
    public TripVideoRenderer(TripTimeline timeline, TripVideoOptions options, int width, int height, double lineWidth)
    {
        (_tl, _opt, Width, Height) = (timeline, options, width, height);
        _frames = options.FrameCount;
        _u = Math.Min(width, height) / 400f;
        _line = (float)lineWidth * _u;
        _outline = _line + Math.Max(1.5f * _u, _line * 0.55f);
        _labelFont = new SKFont(_regular, 11 * _u);
        _valueFont = new SKFont(_bold, 15 * _u);
        _smallFont = new SKFont(_regular, 9 * _u);
        _pad = 8 * _u;
        _rowH = 21 * _u;

        // Größe der Einblendung: breitester Wert über die ganze Fahrt, damit sie während des Videos nicht springt
        _keys = options.Values.Where(k => timeline.ValueAt(k, 0) is not null).Take(TripVideoOptions.MaxValues).ToList();
        float valueW = 0;
        foreach (var k in _keys)
        {
            _labelW = Math.Max(_labelW, _labelFont.MeasureText(timeline.ValueAt(k, 0)!.Value.Label));
            for (int i = 0; i <= 200; i++)
                valueW = Math.Max(valueW, _valueFont.MeasureText(timeline.ValueAt(k, timeline.DurationSeconds * i / 200)!.Value.Value));
        }
        _labelW = Math.Min(_labelW, 130 * _u);
        float margin = 10 * _u, attrH = 16 * _u;
        float w = _keys.Count > 0 ? _labelW + 12 * _u + valueW : 0;
        if (options.Legend) w = Math.Max(w, 120 * _u);
        float h = _keys.Count * _rowH + (options.Legend ? 38 * _u : 0);
        double panelW = 0, panelH = 0;
        if (h > 0)
        {
            w += 2 * _pad;
            h += 2 * _pad;
            bool left = options.Corner is VideoCorner.TopLeft or VideoCorner.BottomLeft;
            bool top = options.Corner is VideoCorner.TopLeft or VideoCorner.TopRight;
            float below = options.Corner == VideoCorner.BottomRight ? attrH : 0; // Platz für die Quellenangabe
            float x = left ? margin : width - margin - w, y = top ? margin : height - margin - below - h;
            _panel = new SKRect(x, y, x + w, y + h);
            (panelW, panelH) = (w + margin, h + margin + below);
        }
        Map = VideoMap.Fit(timeline.Points, width, height, 24 * _u, panelW, panelH, options.Corner);

        _base = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        _canvas = new SKCanvas(_base);
        _canvas.Clear(new SKColor(0xE6, 0xE6, 0xE6));
    }

    /// <summary>Kachel (PNG) in den Hintergrund zeichnen. Alle Kacheln vor dem ersten Bild.</summary>
    public void DrawTile(TilePlacement tile, byte[] png)
    {
        using var img = SKImage.FromEncodedData(png) ?? throw new InvalidDataException("Kachel nicht lesbar");
        // auf ganze Pixel legen, sonst bleiben zwischen den Kacheln feine Linien stehen
        var dst = new SKRect((float)Math.Round(tile.Left), (float)Math.Round(tile.Top),
                             (float)Math.Round(tile.Left + tile.Size), (float)Math.Round(tile.Top + tile.Size));
        _canvas.DrawImage(img, dst, new SKSamplingOptions(SKCubicResampler.Mitchell));
    }

    /// <summary>Zeichnet Bild <paramref name="frame"/> nach <paramref name="target"/>. Bilder der Reihe nach aufrufen.</summary>
    public void Render(int frame, SKCanvas target)
    {
        double t = _tl.TimeAt(frame, _frames);
        if (frame == 0) DrawDot(_canvas, Point(0), 4.5f * _u, StartDot);
        AdvanceTrail(t);
        using (var pixels = _base.PeekPixels())
        using (var img = SKImage.FromPixels(pixels)) // ohne Kopie; DrawBitmap würde das Bild jedes Mal kopieren
            target.DrawImage(img, 0, 0);
        DrawDot(target, Point(t), 6 * _u, Text);
        if (!_panel.IsEmpty) DrawPanel(target, t);
        DrawAttribution(target);
        target.Flush();
    }

    private SKPoint Point(double t)
    {
        var (x, y) = _tl.PositionAt(t);
        var (px, py) = Map.ToPixel(x, y);
        return new SKPoint(px, py);
    }

    private void AdvanceTrail(double t)
    {
        if (t <= _drawnT) return;
        int first = _pieces.Count;
        while (_drawnT < t)
        {
            while (_vertex < _tl.Times.Count - 1 && _tl.Times[_vertex] <= _drawnT) _vertex++;
            double next = _tl.Times[_vertex] > _drawnT ? Math.Min(t, _tl.Times[_vertex]) : t;
            SKPoint a = Point(_drawnT), b = Point(next);
            if (a != b)
            {
                var color = new SKColor(150, 150, 150); // grau = kein Wert
                if (_tl.ColorValueAt((_drawnT + next) / 2) is { } v)
                {
                    var (r, g, bl) = _tl.Scale.Color(v);
                    color = new SKColor(r, g, bl);
                }
                _pieces.Add((a, b, color));
            }
            _drawnT = next;
        }
        if (_pieces.Count == first) return; // Auto steht

        using var paint = new SKPaint { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round };
        paint.StrokeWidth = _outline;
        paint.Color = new SKColor(70, 70, 70); // deckend: überlappende Stücke dürfen nicht dunkler werden
        for (int i = first; i < _pieces.Count; i++) _canvas.DrawLine(_pieces[i].A, _pieces[i].B, paint);

        // Die neue Kontur überdeckt das Ende des bisherigen Trails – dieses Stück noch einmal färben
        int from = first;
        for (float len = 0; from > 0 && len < _outline; from--)
            len += SKPoint.Distance(_pieces[from - 1].A, _pieces[from - 1].B);
        paint.StrokeWidth = _line;
        for (int i = from; i < _pieces.Count; i++)
        {
            paint.Color = _pieces[i].Color;
            _canvas.DrawLine(_pieces[i].A, _pieces[i].B, paint);
        }
        if (from == 0) DrawDot(_canvas, Point(0), 4.5f * _u, StartDot);
    }

    private void DrawDot(SKCanvas c, SKPoint p, float radius, SKColor color)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = SKColors.White };
        c.DrawCircle(p, radius + 1.5f * _u, paint);
        paint.Color = color;
        c.DrawCircle(p, radius, paint);
    }

    private void DrawPanel(SKCanvas c, double t)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = Panel };
        c.DrawRoundRect(_panel, 6 * _u, 6 * _u, paint);
        float left = _panel.Left + _pad, right = _panel.Right - _pad, y = _panel.Top + _pad;
        foreach (var key in _keys)
        {
            var (label, value) = _tl.ValueAt(key, t)!.Value;
            float baseline = y + 15 * _u;
            paint.Color = TextSoft;
            c.DrawText(Ellipsize(label, _labelFont, _labelW), left, baseline, SKTextAlign.Left, _labelFont, paint);
            paint.Color = Text;
            c.DrawText(value, right, baseline, SKTextAlign.Right, _valueFont, paint);
            y += _rowH;
        }
        if (!_opt.Legend) return;

        var o = _tl.Coloring;
        paint.Color = TextSoft;
        c.DrawText(Ellipsize(o.Name, _smallFont, right - left), left, y + 11 * _u, SKTextAlign.Left, _smallFont, paint);
        var bar = new SKRect(left, y + 16 * _u, right, y + 22 * _u);
        var colors = Enumerable.Range(0, 13).Select(i => _tl.Scale.Color(_tl.Scale.Min + (_tl.Scale.Max - _tl.Scale.Min) * i / 12))
                               .Select(k => new SKColor(k.R, k.G, k.B)).ToArray();
        using (var shader = SKShader.CreateLinearGradient(new SKPoint(left, 0), new SKPoint(right, 0), colors, SKShaderTileMode.Clamp))
        using (var fill = new SKPaint { Shader = shader })
            c.DrawRect(bar, fill);
        using (var edge = new SKPaint { IsStroke = true, StrokeWidth = 0.7f * _u, Color = new SKColor(0xB0, 0xB8, 0xC2), IsAntialias = true })
            c.DrawRect(bar, edge);
        string fmt = "F" + o.Decimals, unit = o.Unit.Length > 0 ? " " + o.Unit : "";
        c.DrawText(_tl.Scale.Min.ToString(fmt, Culture), left, y + 33 * _u, SKTextAlign.Left, _smallFont, paint);
        c.DrawText(_tl.Scale.Max.ToString(fmt, Culture) + unit, right, y + 33 * _u, SKTextAlign.Right, _smallFont, paint);
    }

    /// <summary>OSM-Quellenangabe (Lizenzpflicht), in jedem Bild unten rechts.</summary>
    private void DrawAttribution(SKCanvas c)
    {
        var text = T("© OpenStreetMap-Mitwirkende · UpMiiGo");
        float w = _smallFont.MeasureText(text);
        using var paint = new SKPaint { IsAntialias = true, Color = Panel };
        c.DrawRect(new SKRect(Width - w - 10 * _u, Height - 15 * _u, Width, Height), paint);
        paint.Color = TextSoft;
        c.DrawText(text, Width - 5 * _u, Height - 4.5f * _u, SKTextAlign.Right, _smallFont, paint);
    }

    private static string Ellipsize(string s, SKFont font, float max)
    {
        if (font.MeasureText(s) <= max) return s;
        while (s.Length > 1 && font.MeasureText(s + "…") > max) s = s[..^1];
        return s.TrimEnd() + "…";
    }

    public void Dispose()
    {
        _canvas.Dispose();
        _base.Dispose();
        _labelFont.Dispose();
        _valueFont.Dispose();
        _smallFont.Dispose();
    }
}
