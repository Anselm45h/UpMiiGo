using Android.Content;
using Android.Graphics;
using Android.Views;
using MiiBmsReader.Core;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>
/// Punktwolke SOH über Kilometerstand: anonyme Fahrzeuge als blasse Punkte, das eigene Auto
/// hervorgehoben. Antippen zeigt den nächstgelegenen Punkt. Optional nach Fahrzeugjahr eingefärbt und mit Trendlinie.
/// </summary>
public class SohScatterView : View
{
    private IReadOnlyList<SohComparePoint> _others = [];
    private SohComparePoint? _own;
    private string? _emptyText;
    private SohComparePoint? _picked;
    private bool _colorByYear, _showTrend;
    private readonly Paint[] _yearDots;
    private readonly Paint _unknownDot;

    /// <summary>Farbgruppen nach Fahrzeugjahr (Erstzulassung oder Modelljahr). Orange bleibt dem eigenen Auto.</summary>
    public static readonly (string Label, Color Color, int From, int To)[] YearGroups =
    [
        // 18,7 kWh (2013–2019) und 36,8 kWh (ab 2020) erscheinen nie im selben Diagramm
        ("≤2016", Color.Rgb(0x5E, 0x35, 0xB1), 0, 2016),
        ("2017–19", Color.Rgb(0xD8, 0x1B, 0x60), 2017, 2019),
        ("2020", Color.Rgb(0x1E, 0x88, 0xE5), 2020, 2020),
        ("2021", Color.Rgb(0x00, 0x89, 0x7B), 2021, 2021),
        ("2022+", Color.Rgb(0x7C, 0xB3, 0x42), 2022, int.MaxValue),
    ];

    public static readonly Color UnknownYearColor = Color.Rgb(0xB0, 0xB8, 0xC2);

    private readonly float _d;
    private readonly Paint _grid, _axisY, _axisX, _info, _infoBg, _dot, _ownDot, _ownRing, _ownLabel, _ownLabelHalo, _trendLine;

    public SohScatterView(Context ctx) : base(ctx)
    {
        _d = ctx.Resources!.DisplayMetrics!.Density;
        _grid = new Paint { Color = UiTheme.Outline, StrokeWidth = 1 * _d, AntiAlias = true };
        _axisY = Text(10, UiTheme.TextSecondary, Paint.Align.Right!);
        _axisX = Text(10, UiTheme.TextSecondary, Paint.Align.Center!);
        _info = Text(12, UiTheme.TextPrimary, Paint.Align.Left!);
        _infoBg = new Paint { Color = UiTheme.OverlayBg, AntiAlias = true };
        _dot = new Paint { Color = UiTheme.WithAlpha(UiTheme.Primary, 150), AntiAlias = true };
        _ownDot = new Paint { Color = UiTheme.MinMark, AntiAlias = true };
        _ownRing = new Paint { Color = UiTheme.Surface, StrokeWidth = 2.5f * _d, AntiAlias = true };
        _ownRing.SetStyle(Paint.Style.Stroke);
        _ownLabel = Text(12, UiTheme.MinMark, Paint.Align.Left!);
        _ownLabel.FakeBoldText = true;
        // Heller Rand, damit „Du“ auch auf der Trendlinie lesbar bleibt
        _ownLabelHalo = Text(12, UiTheme.Surface, Paint.Align.Left!);
        _ownLabelHalo.FakeBoldText = true;
        _ownLabelHalo.StrokeWidth = 4 * _d;
        _ownLabelHalo.StrokeJoin = Paint.Join.Round;
        _ownLabelHalo.SetStyle(Paint.Style.Stroke);
        _trendLine = new Paint { Color = UiTheme.TextPrimary, StrokeWidth = 2 * _d, AntiAlias = true, StrokeCap = Paint.Cap.Round };
        _trendLine.SetStyle(Paint.Style.Stroke);
        _trendLine.SetPathEffect(new DashPathEffect([8 * _d, 5 * _d], 0));
        _yearDots = YearGroups.Select(g => new Paint { Color = UiTheme.WithAlpha(g.Color, 190), AntiAlias = true }).ToArray();
        _unknownDot = new Paint { Color = UiTheme.WithAlpha(UnknownYearColor, 170), AntiAlias = true };
    }

    /// <summary>Punkte nach Fahrzeugjahr einfärben (Punkte ohne Jahr grau).</summary>
    public bool ColorByYear
    {
        get => _colorByYear;
        set { if (_colorByYear == value) return; _colorByYear = value; Invalidate(); }
    }

    /// <summary>Trendlinie einzeichnen (nur im Bereich der vorhandenen Kilometerstände).</summary>
    public bool ShowTrend
    {
        get => _showTrend;
        set { if (_showTrend == value) return; _showTrend = value; Invalidate(); }
    }

    /// <summary>Trend über alle Punkte inklusive eigenem Auto, null bei zu wenigen Daten.</summary>
    public SohTrend? Trend { get; private set; }

    private Paint DotFor(SohComparePoint p)
    {
        if (!_colorByYear) return _dot;
        if (p.Year is not { } y) return _unknownDot;
        for (int i = 0; i < YearGroups.Length; i++)
            if (y >= YearGroups[i].From && y <= YearGroups[i].To) return _yearDots[i];
        return _unknownDot;
    }

    private Paint Text(float sp, Color c, Paint.Align align) =>
        new() { Color = c, TextSize = sp * _d, AntiAlias = true, TextAlign = align };

    /// <summary>emptyText: Hinweis, wenn weder eigene noch fremde Punkte da sind.</summary>
    public void SetData(IReadOnlyList<SohComparePoint> others, SohComparePoint? own, string? emptyText = null)
    {
        _others = others;
        _own = own;
        _emptyText = emptyText;
        _picked = null;
        Trend = SohTrend.Compute(All);
        Invalidate();
    }

    public IReadOnlyList<SohComparePoint> Others => _others;
    public SohComparePoint? Own => _own;
    public string? EmptyText => _emptyText;

    /// <summary>Gesetzt: Antippen löst das Ereignis aus (z. B. Vollbild) statt einen Punkt auszuwählen.</summary>
    public event Action? Tapped;

    /// <summary>Feste Höhe in der Seite; im Vollbild nimmt das Diagramm den ganzen Platz.</summary>
    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        int h = MeasureSpec.GetMode(heightMeasureSpec) == MeasureSpecMode.Exactly
            ? MeasureSpec.GetSize(heightMeasureSpec)
            : (int)(260 * _d);
        SetMeasuredDimension(MeasureSpec.GetSize(widthMeasureSpec), h);
    }

    private RectF Plot => new(40 * _d, 34 * _d, Width - 12 * _d, Height - 22 * _d);

    private IEnumerable<SohComparePoint> All => _own is null ? _others : _others.Append(_own);

    private (double XMax, double YLo, double YHi) Ranges()
    {
        var all = All.ToList();
        double xMax = all.Count == 0 ? 100_000 : Math.Max(all.Max(p => p.Km) * 1.08, 20_000);
        xMax = Math.Ceiling(xMax / 20_000) * 20_000;
        double lo = all.Count == 0 ? 80 : all.Min(p => p.Soh), hi = all.Count == 0 ? 100 : all.Max(p => p.Soh);
        lo = Math.Floor(Math.Min(lo - 2, 85) / 5) * 5;
        hi = Math.Ceiling(Math.Max(hi + 2, 100) / 5) * 5;
        return (xMax, lo, hi);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return false;
        if (Tapped is not null)
        {
            if (e.Action == MotionEventActions.Down) return true;
            if (e.Action == MotionEventActions.Up) { Tapped.Invoke(); return true; }
            return base.OnTouchEvent(e);
        }
        if (e.Action is MotionEventActions.Down or MotionEventActions.Move)
        {
            var r = Plot;
            var (xMax, lo, hi) = Ranges();
            SohComparePoint? best = null;
            float bestD = float.MaxValue;
            foreach (var p in All)
            {
                float dx = KmX(r, p.Km, xMax) - e.GetX(), dy = SohY(r, p.Soh, lo, hi) - e.GetY();
                float dist = dx * dx + dy * dy;
                if (dist < bestD) { bestD = dist; best = p; }
            }
            _picked = bestD < Math.Pow(40 * _d, 2) ? best : null;
            Parent?.RequestDisallowInterceptTouchEvent(true);
            Invalidate();
            return true;
        }
        return base.OnTouchEvent(e);
    }

    private static float KmX(RectF r, double km, double xMax) => r.Left + (float)(km / xMax) * r.Width();
    private static float SohY(RectF r, double soh, double lo, double hi) => r.Bottom - (float)((soh - lo) / (hi - lo)) * r.Height();

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        var r = Plot;
        var (xMax, lo, hi) = Ranges();

        // Raster und Achsen
        for (double v = lo; v <= hi + 1e-9; v += 5)
        {
            float y = SohY(r, v, lo, hi);
            canvas.DrawLine(r.Left, y, r.Right, y, _grid);
            canvas.DrawText($"{v:0} %", r.Left - 4 * _d, y + 4 * _d, _axisY);
        }
        int steps = 4;
        for (int k = 0; k <= steps; k++)
        {
            double km = xMax * k / steps;
            float x = KmX(r, km, xMax);
            canvas.DrawLine(x, r.Top, x, r.Bottom, _grid);
            var label = (km / 1000).ToString("0") + (k == steps ? " Tkm" : "");
            canvas.DrawText(label, Math.Clamp(x, r.Left + 8 * _d, Width - 22 * _d), Height - 6 * _d, _axisX);
        }

        if (_others.Count == 0 && _own is null)
        {
            _info.Color = UiTheme.TextSecondary;
            canvas.DrawText(_emptyText ?? T("Noch keine Daten."), r.Left + 8 * _d, r.CenterY(), _info);
            return;
        }

        // Ohne Jahr zuerst, damit die farbigen Punkte oben liegen
        foreach (var p in _colorByYear ? _others.OrderBy(o => o.Year is null ? 0 : 1) : (IEnumerable<SohComparePoint>)_others)
            canvas.DrawCircle(KmX(r, p.Km, xMax), SohY(r, p.Soh, lo, hi), (_colorByYear ? 4f : 3.5f) * _d, DotFor(p));

        if (_showTrend && Trend is { } t)
        {
            canvas.Save();
            canvas.ClipRect(r);
            using var path = new Android.Graphics.Path();
            path.MoveTo(KmX(r, t.KmMin, xMax), SohY(r, t.SohAt(t.KmMin), lo, hi));
            path.LineTo(KmX(r, t.KmMax, xMax), SohY(r, t.SohAt(t.KmMax), lo, hi));
            canvas.DrawPath(path, _trendLine);
            canvas.Restore();
        }

        if (_own is { } o)
        {
            float x = KmX(r, o.Km, xMax), y = SohY(r, o.Soh, lo, hi);
            canvas.DrawCircle(x, y, 7 * _d, _ownDot);
            canvas.DrawCircle(x, y, 7 * _d, _ownRing);
            bool right = x < r.Right - 40 * _d;
            _ownLabel.TextAlign = right ? Paint.Align.Left! : Paint.Align.Right!;
            _ownLabelHalo.TextAlign = _ownLabel.TextAlign;
            float labelX = right ? x + 10 * _d : x - 10 * _d, labelY = y - 8 * _d;
            canvas.DrawText(T("Du"), labelX, labelY, _ownLabelHalo);
            canvas.DrawText(T("Du"), labelX, labelY, _ownLabel);
        }

        if (_picked is { } pk)
        {
            var who = ReferenceEquals(pk, _own) ? T("Dein Auto") : T("Anderes Auto");
            var text = Tf("{0}: {1:0.#} % bei {2:0} Tkm", who, pk.Soh, pk.Km / 1000);
            if (pk.Year is { } yr) text += Tf(" · Jahr {0}", yr);
            DrawInfo(canvas, text);
        }
        else
        {
            int n = _others.Count;
            var tapHint = Tapped is not null ? T("Antippen für Vollbild") : T("Antippen für Werte");
            DrawInfo(canvas, n > 0 ? (n == 1 ? Tf("1 Fahrzeug · {0}", tapHint) : Tf("{0} Fahrzeuge · {1}", n, tapHint)) : Tf("Nur dein eigener Wert · {0}", tapHint));
        }
    }

    private void DrawInfo(Canvas canvas, string text)
    {
        float w = _info.MeasureText(text) + 12 * _d;
        canvas.DrawRoundRect(4 * _d, 4 * _d, 4 * _d + w, 26 * _d, 6 * _d, 6 * _d, _infoBg);
        _info.Color = UiTheme.TextPrimary;
        canvas.DrawText(text, 10 * _d, 20 * _d, _info);
    }
}
