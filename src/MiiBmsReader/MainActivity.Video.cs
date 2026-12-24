using Android.Content;
using Android.Text;
using Android.Views;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>Fahrt als Video: Einstellungen, Fortschritt, Teilen/Speichern. Erzeugt wird es in <see cref="TripVideoExporter"/>.</summary>
public partial class MainActivity
{
    private const int SaveVideoRequestCode = 46;
    private string? _pendingSaveVideo;
    private CancellationTokenSource? _videoCts;

    private Button BuildVideoButton()
    {
        var b = UiTheme.StyledButton(this, T("Video erstellen"), UiTheme.ButtonStyle.Outlined);
        b.Click += (_, _) => ShowVideoDialog();
        return b;
    }

    // ---------------------------------------------------------------- Einstellungen

    private TripVideoOptions LoadVideoOptions()
    {
        var p = GetSharedPreferences("upmiigo", FileCreationMode.Private)!;
        var d = new TripVideoOptions();
        var aspects = TripVideoOptions.Aspects;
        return new TripVideoOptions
        {
            Seconds = Math.Clamp(p.GetInt("videoSeconds", d.Seconds), TripVideoOptions.MinSeconds, TripVideoOptions.MaxSeconds),
            Aspect = aspects[Math.Clamp(p.GetInt("videoAspect", 0), 0, aspects.Length - 1)],
            ShortSide = TripVideoOptions.ShortSides.Contains(p.GetInt("videoShortSide", 0)) ? p.GetInt("videoShortSide", 0) : d.ShortSide,
            Corner = (VideoCorner)Math.Clamp(p.GetInt("videoCorner", (int)d.Corner), 0, 3),
            Legend = p.GetBoolean("videoLegend", d.Legend),
            Values = p.GetString("videoValues", null)?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? d.Values,
        };
    }

    private void SaveVideoOptions(TripVideoOptions o) =>
        GetSharedPreferences("upmiigo", FileCreationMode.Private)!.Edit()!
            .PutInt("videoSeconds", o.Seconds)!
            .PutInt("videoAspect", Array.IndexOf(TripVideoOptions.Aspects, o.Aspect))!
            .PutInt("videoShortSide", o.ShortSide)!
            .PutInt("videoCorner", (int)o.Corner)!
            .PutBoolean("videoLegend", o.Legend)!
            .PutString("videoValues", string.Join(',', o.Values))!
            .Apply();

    private void ShowVideoDialog()
    {
        if (_detail is not { } meta) return;
        var samples = _detailSamples;
        var coloring = _mapOptions.FirstOrDefault(o => o.Key == _mapColorKey) ?? TrackColoring.All[0];
        if (TripTimeline.Create(samples, coloring, []) is null)
        {
            SetStatus(T("Kein Video möglich: Die Fahrt hat keine GPS-Daten."));
            return;
        }
        var opt = LoadVideoOptions();

        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        box.SetPadding(Dp(20), Dp(8), Dp(20), 0);

        var seconds = new EditText(this) { Text = opt.Seconds.ToString(), InputType = InputTypes.ClassNumber };
        seconds.SetSelectAllOnFocus(true);
        box.AddView(LabeledRow(Tf("Länge in Sekunden ({0}–{1})", TripVideoOptions.MinSeconds, TripVideoOptions.MaxSeconds), seconds));

        var aspect = MakeSpinner(TripVideoOptions.Aspects.Select(a =>
            $"{a.W}:{a.H}" + (a.W > a.H ? T(" quer") : a.W < a.H ? T(" hoch") : T(" quadratisch"))));
        aspect.SetSelection(Array.IndexOf(TripVideoOptions.Aspects, opt.Aspect));
        box.AddView(LabeledRow(T("Seitenverhältnis"), aspect));

        var size = MakeSpinner(TripVideoOptions.ShortSides.Select(s => $"{s}p"));
        size.SetSelection(Array.IndexOf(TripVideoOptions.ShortSides, opt.ShortSide));
        box.AddView(LabeledRow(T("Auflösung"), size));

        // Reihenfolge wie im Spinner = Reihenfolge von VideoCorner
        var corner = MakeSpinner([T("oben links"), T("oben rechts"), T("unten links"), T("unten rechts")]);
        corner.SetSelection((int)opt.Corner);
        box.AddView(LabeledRow(T("Werte einblenden"), corner));

        CheckBox Check(string text, bool on)
        {
            var c = new CheckBox(this) { Text = text, Checked = on };
            c.SetTextColor(UiTheme.TextPrimary);
            c.ButtonTintList = Android.Content.Res.ColorStateList.ValueOf(UiTheme.Primary);
            box.AddView(c);
            return c;
        }
        var legend = Check(Tf("Farblegende ({0})", coloring.Name), opt.Legend);
        var title = UiTheme.Text(this, 13, UiTheme.TextSecondary, bold: true);
        title.Text = Tf("Werte (höchstens {0})", TripVideoOptions.MaxValues);
        title.SetPadding(0, Dp(10), 0, Dp(4));
        box.AddView(title);
        var values = TripVideoValues.Available(samples)
            .Select(v => (v.Key, Box: Check(v.Label, opt.Values.Contains(v.Key)))).ToList();
        void Limit()
        {
            bool full = values.Count(v => v.Box.Checked) >= TripVideoOptions.MaxValues;
            foreach (var (_, b) in values) UiTheme.SetEnabledVisual(b, b.Checked || !full);
        }
        foreach (var (_, b) in values) b.CheckedChange += (_, _) => Limit();
        Limit();

        var scroll = new ScrollView(this);
        scroll.AddView(box);
        new AlertDialog.Builder(this)
            .SetTitle(T("Video erstellen"))!
            .SetView(scroll)!
            .SetPositiveButton(T("Erstellen"), (_, _) =>
            {
                var chosen = opt with
                {
                    Seconds = Math.Clamp(int.TryParse(seconds.Text, out var s) ? s : opt.Seconds,
                                         TripVideoOptions.MinSeconds, TripVideoOptions.MaxSeconds),
                    Aspect = TripVideoOptions.Aspects[Math.Max(0, aspect.SelectedItemPosition)],
                    ShortSide = TripVideoOptions.ShortSides[Math.Max(0, size.SelectedItemPosition)],
                    Corner = (VideoCorner)Math.Max(0, corner.SelectedItemPosition),
                    Legend = legend.Checked,
                    Values = values.Where(v => v.Box.Checked).Select(v => v.Key).ToList(),
                };
                SaveVideoOptions(chosen);
                if (TripTimeline.Create(samples, coloring, chosen.Values) is { } timeline)
                    _ = CreateVideoAsync(meta, timeline, chosen);
            })!
            .SetNegativeButton(T("Abbrechen"), (_, _) => { })!
            .Show();
    }

    // ---------------------------------------------------------------- Erzeugen

    private async Task CreateVideoAsync(RecordingMeta meta, TripTimeline timeline, TripVideoOptions options)
    {
        if (_videoCts is not null) return;
        using var cts = new CancellationTokenSource();
        _videoCts = cts;

        var bar = new ProgressBar(this, null, Android.Resource.Attribute.ProgressBarStyleHorizontal) { Max = 100, Indeterminate = true };
        var hint = UiTheme.Text(this, 14, UiTheme.TextSecondary);
        hint.Text = T("Karte wird geladen …");
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        box.SetPadding(Dp(24), Dp(12), Dp(24), 0);
        box.AddView(bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        box.AddView(hint);
        var dialog = new AlertDialog.Builder(this)
            .SetTitle(T("Video wird erstellt"))!
            .SetView(box)!
            .SetCancelable(false)!
            .SetNegativeButton(T("Abbrechen"), (_, _) => cts.Cancel())!
            .Show();
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);

        string? path = null, error = null;
        try
        {
            var dir = CsvShareProvider.ExportDirectory(this);
            Directory.CreateDirectory(dir);
            foreach (var f in Directory.GetFiles(dir, "*.mp4")) File.Delete(f);
            var safe = string.Concat(meta.Name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) || c == ':' ? '-' : c));
            var target = System.IO.Path.Combine(dir, $"UpMiiGo {safe}.mp4");
            var progress = new Progress<int>(p =>
            {
                bar.Indeterminate = false;
                bar.Progress = p;
                hint.Text = Tf("{0} % – bitte die App geöffnet lassen", p);
            });
            await TripVideoExporter.ExportAsync(this, timeline, options, AppSession.MapLineWidth, target, progress, cts.Token);
            path = target;
        }
        catch (System.OperationCanceledException) { }
        catch (MapTilesException) { error = T("Die Karte konnte nicht geladen werden. Besteht eine Internetverbindung?"); }
        catch (NotSupportedException) { error = T("Dieses Gerät unterstützt keinen passenden Video-Encoder."); }
        catch (Exception ex) { error = ex.Message; }
        finally { _videoCts = null; }

        if (IsDestroyed) return;
        ApplyKeepScreenOn();
        dialog?.Dismiss();
        if (error is not null)
            new AlertDialog.Builder(this).SetTitle(T("Video-Export fehlgeschlagen"))!.SetMessage(error)!
                .SetPositiveButton(T("OK"), (_, _) => { })!.Show();
        else if (path is not null)
            new AlertDialog.Builder(this).SetTitle(T("Video fertig"))!
                .SetMessage(Tf("{0} s · {1:0.0} MB", options.Seconds, new FileInfo(path).Length / 1e6))!
                .SetPositiveButton(T("Teilen"), (_, _) => ShareVideo(path))!
                .SetNeutralButton(T("Speichern"), (_, _) => SaveVideoAs(path))!
                .SetNegativeButton(T("Schließen"), (_, _) => { })!
                .Show();
    }

    // ---------------------------------------------------------------- Teilen, Speichern

    private void ShareVideo(string path)
    {
        var uri = CsvShareProvider.UriFor(System.IO.Path.GetFileName(path));
        var send = new Intent(Intent.ActionSend);
        send.SetType("video/mp4");
        send.PutExtra(Intent.ExtraStream, uri);
        send.PutExtra(Intent.ExtraSubject, System.IO.Path.GetFileNameWithoutExtension(path));
        send.ClipData = ClipData.NewRawUri("", uri);
        send.AddFlags(ActivityFlags.GrantReadUriPermission);
        StartActivity(Intent.CreateChooser(send, T("Video teilen")));
    }

    private void SaveVideoAs(string path)
    {
        _pendingSaveVideo = path;
        var i = new Intent(Intent.ActionCreateDocument);
        i.AddCategory(Intent.CategoryOpenable);
        i.SetType("video/mp4");
        i.PutExtra(Intent.ExtraTitle, System.IO.Path.GetFileName(path));
        StartActivityForResult(i, SaveVideoRequestCode);
    }

    /// <summary>Wird von OnActivityResult aufgerufen.</summary>
    private async void OnSaveVideoResult(Result resultCode, Intent? data)
    {
        var path = _pendingSaveVideo;
        _pendingSaveVideo = null;
        if (resultCode != Result.Ok || data?.Data is not { } uri || path is null) return;
        try
        {
            await Task.Run(() =>
            {
                using var output = ContentResolver!.OpenOutputStream(uri, "wt")!;
                using var input = File.OpenRead(path);
                input.CopyTo(output);
            });
            SetStatus(T("Video gespeichert"));
        }
        catch (Exception ex)
        {
            SetStatus(T("Speichern fehlgeschlagen: ") + ex.Message);
        }
    }
}
