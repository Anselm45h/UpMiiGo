using System.Globalization;
using Android.Content;
using Android.Graphics;
using Android.Views;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>Karte einer Fahrt als PNG teilen/speichern, optional mit Fahrtdaten als Overlay.</summary>
public partial class MainActivity
{
    private const int SaveImageRequestCode = 45;
    private string? _pendingSaveImage;
    private bool _mapOverlay = true;

    private View BuildMapExportControls()
    {
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        box.SetPadding(0, Dp(10), 0, 0);

        var overlay = new CheckBox(this) { Text = T("Fahrtdaten im Bild einblenden"), Checked = _mapOverlay };
        overlay.SetTextColor(UiTheme.TextPrimary);
        overlay.ButtonTintList = Android.Content.Res.ColorStateList.ValueOf(UiTheme.Primary);
        overlay.CheckedChange += (_, e) => _mapOverlay = e.IsChecked;
        box.AddView(overlay);

        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        var share = UiTheme.StyledButton(this, T("Bild teilen"), UiTheme.ButtonStyle.Outlined);
        share.Click += (_, _) => ShareMapImage();
        row.AddView(share, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { RightMargin = Dp(6) });
        var save = UiTheme.StyledButton(this, T("Bild speichern"), UiTheme.ButtonStyle.Outlined);
        save.Click += (_, _) => SaveMapImageAs();
        row.AddView(save, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { LeftMargin = Dp(6) });
        box.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(4) });
        box.AddView(BuildVideoButton(), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(8) });
        return box;
    }

    private void ShareMapImage()
    {
        if (ExportMapImage() is not { } path) return;
        var uri = CsvShareProvider.UriFor(System.IO.Path.GetFileName(path));
        var send = new Intent(Intent.ActionSend);
        send.SetType("image/png");
        send.PutExtra(Intent.ExtraStream, uri);
        send.PutExtra(Intent.ExtraSubject, System.IO.Path.GetFileNameWithoutExtension(path));
        send.ClipData = ClipData.NewRawUri("", uri);
        send.AddFlags(ActivityFlags.GrantReadUriPermission);
        StartActivity(Intent.CreateChooser(send, T("Karte teilen")));
    }

    private void SaveMapImageAs()
    {
        if (ExportMapImage() is not { } path) return;
        _pendingSaveImage = path;
        var i = new Intent(Intent.ActionCreateDocument);
        i.AddCategory(Intent.CategoryOpenable);
        i.SetType("image/png");
        i.PutExtra(Intent.ExtraTitle, System.IO.Path.GetFileName(path));
        StartActivityForResult(i, SaveImageRequestCode);
    }

    /// <summary>Wird von OnActivityResult aufgerufen.</summary>
    private void OnSaveImageResult(Result resultCode, Intent? data)
    {
        var path = _pendingSaveImage;
        _pendingSaveImage = null;
        if (resultCode != Result.Ok || data?.Data is not { } uri || path is null) return;
        try
        {
            using var output = ContentResolver!.OpenOutputStream(uri, "wt")!;
            using var input = File.OpenRead(path);
            input.CopyTo(output);
            SetStatus(T("Bild gespeichert"));
        }
        catch (Exception ex)
        {
            SetStatus(T("Speichern fehlgeschlagen: ") + ex.Message);
        }
    }

    /// <summary>Rendert Karte (+ Overlay) in eine PNG-Datei im Export-Ordner.</summary>
    private string? ExportMapImage()
    {
        if (_map is null || _detail is not { } meta)
        {
            SetStatus(T("Bitte zuerst die Karte anzeigen."));
            return null;
        }
        try
        {
            using var mapBmp = _map.RenderBitmap();
            if (mapBmp is null)
            {
                SetStatus(T("Karte konnte nicht gerendert werden."));
                return null;
            }
            using var bmp = ComposeMapImage(mapBmp, meta);

            var dir = CsvShareProvider.ExportDirectory(this);
            Directory.CreateDirectory(dir);
            foreach (var f in Directory.GetFiles(dir, "*.png")) File.Delete(f);
            var safe = string.Concat(meta.Name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) || c == ':' ? '-' : c));
            var path = System.IO.Path.Combine(dir, $"UpMiiGo {safe}.png");
            using (var fs = File.Create(path))
                bmp.Compress(Bitmap.CompressFormat.Png!, 100, fs);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Java.Lang.Exception)
        {
            SetStatus(T("Bild-Export fehlgeschlagen: ") + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Setzt das Exportbild zusammen. Mit Overlay kommen die Fahrtdaten in einen Kopfbereich über der Karte
    /// und die Farblegende in einen Fußbereich darunter – so verdecken sie den Track nicht.
    /// </summary>
    private Bitmap ComposeMapImage(Bitmap map, RecordingMeta meta)
    {
        var de = MiiBmsReader.Core.Loc.Culture;
        var L = UiTheme.LightColors; // Bild bleibt immer hell, auch im dunklen Design
        int w = map.Width, mapH = map.Height;
        float u = w / 400f; // Maßstab: Schrift wächst mit der Bildbreite
        float pad = 10 * u, lh = 4 * u;

        Paint Txt(float size, Color col, bool bold = false) => new()
        {
            Color = col, TextSize = size * u, AntiAlias = true,
            FakeBoldText = bold,
        };
        var stroke = new Paint { Color = L.Outline, AntiAlias = true, StrokeWidth = 1 * u };
        stroke.SetStyle(Paint.Style.Stroke);
        var attr = Txt(9, L.TextSecondary);
        attr.TextAlign = Paint.Align.Right;
        var attrText = T("© OpenStreetMap-Mitwirkende · UpMiiGo");

        // ---- Kopf: Fahrtdaten
        var lines = new List<(string Text, Paint P)>();
        if (_mapOverlay)
        {
            lines.Add((meta.Name, Txt(15, L.Primary, bold: true)));
            lines.Add((DateTimeText(meta.StartUtc.ToLocalTime(), weekday: "dddd,"), Txt(11, L.TextSecondary)));
            var body = Txt(12, L.TextPrimary);
            var facts = new List<string>
            {
                Tf("{0} km · {1:hh\\:mm} h", meta.EffectiveDistanceKm.ToString("0.0", de), meta.Duration)
                    + (meta.MaxSpeedKmh is { } vmax ? Tf(" · max. {0} km/h", vmax.ToString("0", de)) : ""),
            };
            if (meta.ConsumptionKWhPer100Km is { } cons && meta.NetEnergyKWh > 0.05)
                facts.Add(Tf("Verbrauch {0} kWh/100 km · {1} kWh", cons.ToString("0.0", de), meta.NetEnergyKWh.ToString("0.0", de)));
            if (meta.SocStart is { } s0 && meta.SocEnd is { } s1)
                facts.Add(Tf("SoC {0} % → {1} %", s0.ToString("0", de), s1.ToString("0", de)));
            if (meta.StartPlace is { Length: > 0 } sp) facts.Add(T("Start: ") + sp);
            if (meta.EndPlace is { Length: > 0 } ep) facts.Add(T("Ziel: ") + ep);
            lines.AddRange(facts.Select(f => (f, body)));

            float maxW = w - 2 * pad;
            for (int i = 0; i < lines.Count; i++)
            {
                var (t, p) = lines[i];
                while (t.Length > 4 && p.MeasureText(t) > maxW) t = t[..^2];
                if (t != lines[i].Text) t = t.TrimEnd() + "…";
                lines[i] = (t, p);
            }
        }
        float headH = lines.Count == 0 ? 0 : lines.Sum(l => l.P.TextSize + lh) - lh + 2 * pad;

        // ---- Fuß: Farblegende + Attribution
        var opt = _mapOverlay ? _mapOptions.FirstOrDefault(o => o.Key == _mapColorKey) : null;
        var small = Txt(10, L.TextSecondary);
        var title = Txt(11, L.TextPrimary, bold: true);
        float footH = _mapOverlay
            ? (opt is null ? 0 : title.TextSize + 4 * u + 8 * u + small.TextSize + 4 * u) + 2 * pad + attr.TextSize + 4 * u
            : 0;

        int h = (int)Math.Ceiling(headH + mapH + footH);
        var bmp = Bitmap.CreateBitmap(w, h, Bitmap.Config.Argb8888!)!;
        var c = new Canvas(bmp);
        c.DrawColor(L.Surface);
        c.DrawBitmap(map, 0, headH, null);

        if (headH > 0)
        {
            float y = pad;
            foreach (var (t, p) in lines)
            {
                y += p.TextSize;
                c.DrawText(t, pad, y - p.Descent() * 0.3f, p);
                y += lh;
            }
            c.DrawLine(0, headH, w, headH, stroke);
        }

        if (footH > 0)
        {
            float top = headH + mapH;
            c.DrawLine(0, top, w, top, stroke);
            if (opt is not null)
            {
                var range = _map!.Scale;
                string fmt = "F" + opt.Decimals;
                string unit = opt.Unit.Length > 0 ? " " + opt.Unit : "";
                c.DrawText(opt.Name, pad, top + pad + title.TextSize * 0.8f, title);
                float by = top + pad + title.TextSize + 4 * u;
                var bar = new RectF(pad, by, w - pad, by + 8 * u);
                int steps = 60;
                var seg = new Paint();
                for (int i = 0; i < steps; i++)
                {
                    var (r, g, b) = range.Color(range.Min + (range.Max - range.Min) * (i + 0.5) / steps);
                    seg.Color = Color.Rgb(r, g, b);
                    c.DrawRect(bar.Left + bar.Width() * i / steps, bar.Top, bar.Left + bar.Width() * (i + 1) / steps + 1, bar.Bottom, seg);
                }
                c.DrawRect(bar, stroke);
                float ty = bar.Bottom + small.TextSize + 2 * u;
                c.DrawText(range.Min.ToString(fmt, de) + unit, bar.Left, ty, small);
                small.TextAlign = Paint.Align.Right;
                c.DrawText(range.Max.ToString(fmt, de) + unit, bar.Right, ty, small);
            }
            // OSM-Attribution (Lizenzpflicht) und Herkunft
            c.DrawText(attrText, w - pad, h - 5 * u, attr);
        }
        else
        {
            // Ohne Overlay: Attribution unten rechts auf der Karte
            var panel = new Paint { Color = Color.Argb(225, 255, 255, 255), AntiAlias = true };
            float aw = attr.MeasureText(attrText);
            c.DrawRect(new RectF(w - aw - 10 * u, h - attr.TextSize - 8 * u, w, h), panel);
            c.DrawText(attrText, w - 5 * u, h - 5 * u, attr);
        }
        return bmp;
    }
}
