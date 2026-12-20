using Android.Graphics;
using MiiBmsReader.Core;

namespace MiiBmsReader.Platform;

/// <summary>
/// Zeichnet die große SOC-Anzeige für Android Auto als Bild: Ring (grün/gelb/rot) mit Prozentzahl,
/// darunter eine Zeile mit Leistung und Temperatur. Android Auto erlaubt keine eigenen Views,
/// ein Bild im PaneTemplate ist der einzige Weg zu einer großen Zahl.
/// Das letzte Bild wird wiederverwendet, solange sich der Inhalt nicht ändert.
/// </summary>
internal static class CarSocGauge
{
    // Klein halten: das Bild geht unkomprimiert über Binder zum Auto (288² · 4 Byte ≈ 330 KB)
    private const int Size = 288;

    private static string? _key;
    private static Bitmap? _bitmap;
    private static readonly object Gate = new();

    public static Bitmap Render(double? soc, string sub, string info, bool warn, bool dark)
    {
        var level = CarSoc.Level(soc);
        string big = CarSoc.BigText(soc);
        string key = string.Join("|", big, level, sub, info, warn, dark);
        lock (Gate)
        {
            if (_bitmap is not null && _key == key) return _bitmap;
            _bitmap = Draw(soc, big, level, sub, info, warn, dark);
            _key = key;
            return _bitmap;
        }
    }

    private static Bitmap Draw(double? soc, string big, SocLevel level, string sub, string info, bool warn, bool dark)
    {
        var bmp = Bitmap.CreateBitmap(Size, Size, Bitmap.Config.Argb8888!)!;
        using var c = new Canvas(bmp);

        var fg = dark ? Color.White : Color.ParseColor("#202124");
        var dim = dark ? Color.ParseColor("#B3FFFFFF") : Color.ParseColor("#99000000");
        var track = dark ? Color.ParseColor("#33FFFFFF") : Color.ParseColor("#1F000000");
        var accent = level switch
        {
            SocLevel.Ok => Color.ParseColor("#34A853"),
            SocLevel.Low => Color.ParseColor("#FBBC04"),
            SocLevel.Critical => Color.ParseColor("#EA4335"),
            _ => track,
        };

        // Ring: 270° offen nach unten, Füllung im Uhrzeigersinn ab links unten
        float stroke = Size * 0.085f;
        float inset = stroke / 2 + 2;
        var oval = new RectF(inset, inset, Size - inset, Size - inset);
        using (var p = new Paint(PaintFlags.AntiAlias))
        {
            p.SetStyle(Paint.Style.Stroke);
            p.StrokeWidth = stroke;
            p.StrokeCap = Paint.Cap.Round;
            p.Color = track;
            c.DrawArc(oval, 135, 270, false, p);
            float sweep = 270 * Math.Clamp(CarSoc.Fraction(soc), 0f, 1f);
            if (sweep > 0.5f)
            {
                p.Color = accent;
                c.DrawArc(oval, 135, sweep, false, p);
            }
        }

        float cx = Size / 2f;
        var bold = Typeface.Create(Typeface.Default, TypefaceStyle.Bold);

        // Große Zahl mit kleinerem "%"
        using (var num = new Paint(PaintFlags.AntiAlias) { Color = fg, TextSize = Size * 0.34f })
        using (var pct = new Paint(PaintFlags.AntiAlias) { Color = fg, TextSize = Size * 0.15f })
        {
            num.SetTypeface(bold);
            pct.SetTypeface(bold);
            float wNum = num.MeasureText(big);
            float wPct = soc is null ? 0 : pct.MeasureText(" %");
            float x = cx - (wNum + wPct) / 2;
            float baseline = Size * 0.56f;
            c.DrawText(big, x, baseline, num);
            if (soc is not null) c.DrawText(" %", x + wNum, baseline, pct);
        }

        // Unterzeile im Ring (z. B. "absolut 52,5 %" oder Lesefehler)
        if (sub.Length > 0)
            using (var p = new Paint(PaintFlags.AntiAlias) { Color = warn ? Color.ParseColor("#EA4335") : dim, TextSize = Size * 0.065f })
            {
                p.TextAlign = Paint.Align.Center;
                c.DrawText(Fit(sub, p, Size * 0.62f), cx, Size * 0.70f, p);
            }

        // Leistung und Temperatur in der Öffnung unten
        if (info.Length > 0)
            using (var p = new Paint(PaintFlags.AntiAlias) { Color = fg, TextSize = Size * 0.075f })
            {
                p.SetTypeface(bold);
                p.TextAlign = Paint.Align.Center;
                c.DrawText(Fit(info, p, Size * 0.9f), cx, Size * 0.95f, p);
            }

        return bmp;
    }

    /// <summary>Text kürzen, bis er in die Breite passt.</summary>
    private static string Fit(string text, Paint p, float width)
    {
        if (p.MeasureText(text) <= width) return text;
        while (text.Length > 1 && p.MeasureText(text + "…") > width) text = text[..^1];
        return text + "…";
    }
}
