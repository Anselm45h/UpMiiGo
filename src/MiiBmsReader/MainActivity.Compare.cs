using Android.Graphics;
using Android.Text;
using Android.Text.Method;
using Android.Text.Style;
using Android.Views;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>
/// Anonymer SOH-Vergleich: Erste-Start-Frage, Punktwolke SOH über km im Reiter „SOH“ (Vollbild beim Antippen),
/// Einstellungen (Ein/Aus, Meine Daten löschen) und Datenschutzhinweis.
/// </summary>
public partial class MainActivity
{
    private SohScatterView _scatter = null!;
    private TextView _compareStatus = null!, _compareOwn = null!;
    private LinearLayout _compareOptInCard = null!;
    private Switch? _shareSwitch;
    private Button? _shareDelete;
    private TextView? _shareInfo;
    private TextView _yearLegend = null!, _trendInfo = null!;
    private EditText? _regYearInput;
    private TextView? _yearInfo;
    private Switch? _shareYearSwitch;
    private bool _yearInputUpdating;
    private int _compareLoadSeq;

    // ---------------------------------------------------------------- Abschnitt im Reiter „SOH“

    /// <summary>Punktwolke direkt unter „Geschätzter SOH“. Antippen öffnet sie im Vollbild.</summary>
    private void AddCompareSection(LinearLayout page)
    {
        page.AddView(UiTheme.SectionTitle(this, T("Vergleich mit anderen Fahrzeugen")));
        var card = UiTheme.Card(this);
        _compareOwn = UiTheme.Text(this, 14, UiTheme.TextPrimary, bold: true);
        _compareOwn.SetPadding(0, 0, 0, Dp(6));
        card.AddView(_compareOwn);
        _scatter = new SohScatterView(this);
        _scatter.Tapped += ShowCompareFullscreen;
        card.AddView(_scatter);
        var legend = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        legend.Text = T("X: Kilometerstand (Tausend km) · Y: geschätzter SOH · orange = dein Auto");
        legend.Gravity = GravityFlags.Center;
        card.AddView(legend);
        _yearLegend = YearLegend();
        card.AddView(_yearLegend);
        _trendInfo = TrendInfo();
        card.AddView(_trendInfo);
        card.AddView(SettingSwitch(T("Nach Fahrzeugjahr einfärben"),
            T("Farbe = Jahr der Erstzulassung oder Modelljahr, grau = unbekannt."),
            CompareColorByYear, on =>
            {
                CompareColorByYear = on;
                _scatter.ColorByYear = on;
                _yearLegend.Visibility = on ? ViewStates.Visible : ViewStates.Gone;
            }), TopMargin(6));
        card.AddView(SettingSwitch(T("Trendlinie anzeigen"),
            T("Lineare Regression über alle angezeigten Fahrzeuge, inklusive deinem."),
            CompareShowTrend, on =>
            {
                CompareShowTrend = on;
                _scatter.ShowTrend = on;
                RenderTrendInfo(_trendInfo, _scatter);
            }), TopMargin(6));
        _scatter.ShowTrend = CompareShowTrend;
        RenderTrendInfo(_trendInfo, _scatter);
        _scatter.ColorByYear = CompareColorByYear;
        _yearLegend.Visibility = CompareColorByYear ? ViewStates.Visible : ViewStates.Gone;
        _compareStatus = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        _compareStatus.SetLineSpacing(0, 1.15f);
        _compareStatus.SetPadding(0, Dp(8), 0, 0);
        card.AddView(_compareStatus);
        card.AddView(PrivacyLink(), TopMargin(6));
        page.AddView(card);

        // Hinweis, wenn nicht geteilt wird
        _compareOptInCard = UiTheme.Card(this);
        _compareOptInCard.Background = UiTheme.Rounded(this, UiTheme.PrimarySoft, 14);
        var hint = UiTheme.Text(this, 14, UiTheme.TextPrimary);
        hint.SetLineSpacing(0, 1.15f);
        hint.Text = T("Du siehst nur deinen eigenen Wert. Die Werte anderer Fahrzeuge siehst du, wenn du deinen " +
                    "SOH und Kilometerstand ebenfalls anonym teilst. Gesendet werden nur gerundete Werte, keine FIN und kein Standort.");
        _compareOptInCard.AddView(hint);
        var join = UiTheme.StyledButton(this, T("Anonym teilen …"), UiTheme.ButtonStyle.Filled);
        join.Click += (_, _) => AskShare(fromUser: true);
        _compareOptInCard.AddView(join, TopMargin(10));
        page.AddView(_compareOptInCard, TopMargin(12));

        SohShareClient.Changed += OnShareChanged;
    }

    /// <summary>Punktwolke bildschirmfüllend; dort zeigt Antippen die Werte eines Punktes.</summary>
    private void ShowCompareFullscreen()
    {
        var dlg = new Dialog(this, Android.Resource.Style.ThemeDeviceDefaultLightNoActionBarFullscreen);
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetBackgroundColor(UiTheme.Surface);
        root.SetPadding(Dp(12), Dp(12), Dp(12), Dp(12));

        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        var title = UiTheme.Text(this, 18, UiTheme.TextPrimary, bold: true);
        title.Text = T("SOH im Vergleich");
        head.AddView(title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        var close = UiTheme.StyledButton(this, T("Schließen"), UiTheme.ButtonStyle.Outlined);
        close.Click += (_, _) => dlg.Dismiss();
        head.AddView(close, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(40)));
        root.AddView(head);

        var own = UiTheme.Text(this, 14, UiTheme.TextPrimary);
        own.Text = _compareOwn.Text;
        own.SetPadding(0, Dp(8), 0, Dp(4));
        root.AddView(own);

        var big = new SohScatterView(this) { ColorByYear = _scatter.ColorByYear, ShowTrend = _scatter.ShowTrend };
        big.SetData(_scatter.Others, _scatter.Own, _scatter.EmptyText);
        root.AddView(big, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
        if (big.ColorByYear) root.AddView(YearLegend());
        var trend = TrendInfo();
        RenderTrendInfo(trend, big);
        root.AddView(trend);

        var legend = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        legend.Text = T("X: Kilometerstand (Tausend km) · Y: geschätzter SOH · orange = dein Auto · Punkt antippen für Werte");
        legend.Gravity = GravityFlags.Center;
        root.AddView(legend);

        // Ab Android 15 randlos: Platz für Status- und Navigationsleiste lassen
        root.SetOnApplyWindowInsetsListener(new InsetsListener((v, insets) =>
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(30)) return;
            var bars = insets.GetInsets(WindowInsets.Type.SystemBars());
            v.SetPadding(Dp(12), Dp(12) + bars.Top, Dp(12), Dp(12) + bars.Bottom);
        }));

        dlg.SetContentView(root);
        dlg.Show();
    }

    private void OnShareChanged() => RunOnUiThread(() =>
    {
        RenderShareSetting();
        if (_currentPage == Page.Soh) RenderCompare(reload: false);
    });

    private void RenderCompare(bool reload = true)
    {
        bool optedIn = SohShareClient.IsOptedIn(this);
        _compareOptInCard.Visibility = optedIn ? ViewStates.Gone : ViewStates.Visible;

        var data = SohShare.BuildData(AppSession.Soh(this).Load(), AppSession.SohMinDeltaSoc);
        // Für die Grafik mit demselben festen Versatz wie auf dem Server (gegen Streifen bei 1.000-km-Rundung)
        var ownId = optedIn ? SohShareClient.InstallId(this) : null;
        var own = data is null ? null
            : new SohComparePoint(ownId is null ? data.Km : SohShare.JitterKm(ownId, data.Km), data.Soh, SohShareClient.YearToShare(this));
        _compareOwn.Text = data is null
            ? T("Dein Auto: noch keine SOH-Schätzung")
            : Tf("Dein Auto: {0} % bei {1} Tsd. km", data.Soh.ToString("0.#", De), (data.Km / 1000).ToString("0", De));

        var lines = new List<string>();
        if (optedIn)
        {
            lines.Add(SohShareClient.LastUploadUtc(this) is { } t
                ? Tf("Du teilst anonym. Zuletzt gesendet: {0}.", Fmt(t))
                : T("Du teilst anonym. Gesendet wird, sobald eine SOH-Schätzung mit km-Stand vorliegt."));
        }
        else lines.Add(T("Du teilst nicht. Es werden keine Daten gesendet oder abgerufen."));
        if (!AppSession.SohEnabled && own is null)
            lines.Add(T("Für eine eigene Schätzung die SOH-Datenerfassung unter Einstellungen einschalten."));
        _compareStatus.Text = string.Join("\n", lines);

        _scatter.SetData([], own, optedIn ? T("Lade Vergleichsdaten …") : T("Noch keine eigene SOH-Schätzung."));
        RenderTrendInfo(_trendInfo, _scatter);
        if (!optedIn || !reload) return;

        int seq = ++_compareLoadSeq;
        _ = Task.Run(async () =>
        {
            await SohShareClient.SyncAsync(this);
            var (points, error) = await SohShareClient.LoadPointsAsync(this);
            RunOnUiThread(() =>
            {
                if (seq != _compareLoadSeq) return;
                // Der eigene Eintrag kommt auch vom Server → einmal herausnehmen, er wird hervorgehoben gezeichnet
                var others = points.ToList();
                if (own is not null)
                {
                    int i = others.FindIndex(p => Math.Abs(p.Km - own.Km) < 0.5 && Math.Abs(p.Soh - own.Soh) < 0.01);
                    if (i >= 0) others.RemoveAt(i);
                }
                _scatter.SetData(others, own, error ?? T("Noch keine Vergleichsdaten."));
                RenderTrendInfo(_trendInfo, _scatter);
                if (error is not null) _compareStatus.Text += "\n" + error;
                else if (others.Count > 0) _compareStatus.Text += Tf("\n{0} weitere Fahrzeuge im Vergleich.", others.Count);
            });
        });
    }

    // ---------------------------------------------------------------- Erste-Start-Frage

    /// <summary>Beim Start einmal fragen (oder nach „Später erinnern“ erneut).</summary>
    private void MaybeAskShare()
    {
        if (SohShareClient.ShouldAsk(this)) AskShare(fromUser: false);
    }

    private void AskShare(bool fromUser)
    {
        var msg = new SpannableStringBuilder();
        msg.Append(
            T("Möchtest du deinen geschätzten Batteriezustand (SOH) anonym mit anderen Mii-, e-up!- und Citigo-Fahrern vergleichen?\n\n" +
            "Gesendet werden nur: SOH, Kilometerstand auf 1.000 km gerundet, die Akku-Variante und das Modell deines OBD-Adapters (z. B. „OBDLink LX“) und das Fahrzeugjahr (nur das Jahr, abschaltbar). " +
            "Gesendet wird nur bei geöffneter App, höchstens einmal am Tag und nur, wenn sich ein Wert geändert hat, sonst einmal pro Woche. " +
            "Keine FIN, kein Standort, kein Konto. Du kannst jederzeit unter Einstellungen widerrufen und deine Daten löschen.\n\n"));
        int start = msg.Length();
        msg.Append(T("Datenschutzhinweis lesen"));
        msg.SetSpan(new ActionSpan(ShowPrivacy), start, msg.Length(), SpanTypes.ExclusiveExclusive);

        var text = UiTheme.Text(this, 15, UiTheme.TextPrimary);
        text.SetLineSpacing(0, 1.15f);
        text.TextFormatted = msg;
        text.MovementMethod = LinkMovementMethod.Instance;
        text.SetPadding(Dp(24), Dp(12), Dp(24), 0);

        var b = new AlertDialog.Builder(this)
            .SetTitle(T("SOH anonym vergleichen?"))!
            .SetView(text)!
            .SetCancelable(fromUser)!
            .SetPositiveButton(T("Ja, teilen"), (_, _) => SetShareEnabled(true))!
            .SetNegativeButton(T("Nein"), (_, _) =>
            {
                if (!fromUser) SohShareClient.OptOut(this);
            })!;
        if (!fromUser)
            b.SetNeutralButton(T("Später erinnern"), (_, _) => SohShareClient.RemindLater(this));
        b.Show();
    }

    private void SetShareEnabled(bool on)
    {
        if (on)
        {
            SohShareClient.OptIn(this);
            SetStatus(T("Anonymer SOH-Vergleich eingeschaltet"));
            _ = SohShareClient.SyncAsync(this, force: true);
            if (!AppSession.SohEnabled)
            {
                new AlertDialog.Builder(this)
                    .SetTitle(T("SOH-Datenerfassung einschalten?"))!
                    .SetMessage(T("Für den Vergleich braucht die App eine eigene SOH-Schätzung. Dafür sammelt die " +
                                "SOH-Datenerfassung im Hintergrund Messpunkte. Jetzt einschalten?"))!
                    .SetPositiveButton(T("Einschalten"), (_, _) => SetSohEnabled(true))!
                    .SetNegativeButton(T("Später"), (_, _) => { })!
                    .Show();
            }
        }
        else
        {
            SohShareClient.OptOut(this);
            if (SohShareClient.HasUploaded(this))
                SetStatus(T("Vergleich aus. Bereits gesendete Werte kannst du mit „Meine Daten löschen“ entfernen."));
        }
        RenderShareSetting();
        if (_currentPage == Page.Soh) RenderCompare();
    }

    // ---------------------------------------------------------------- Einstellungen

    private View BuildShareSetting()
    {
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        box.AddView(SettingSwitch(T("Anonymer SOH-Vergleich"),
            T("Teilt SOH-Schätzung, km-Stand (auf 1.000 km gerundet), Akku-Variante, Adaptermodell und Fahrzeugjahr ohne FIN, Standort oder Konto. " +
            "Dafür siehst du die Werte anderer Fahrzeuge im Reiter „SOH“."),
            SohShareClient.IsOptedIn(this), on =>
            {
                if (on == SohShareClient.IsOptedIn(this)) return;
                SetShareEnabled(on);
            }, sw => _shareSwitch = sw));

        _shareInfo = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        _shareInfo.SetLineSpacing(0, 1.15f);
        _shareInfo.SetTextIsSelectable(true);
        _shareInfo.SetPadding(0, Dp(4), 0, Dp(6));
        box.AddView(_shareInfo);

        box.AddView(BuildYearSetting());

        _shareDelete = UiTheme.StyledButton(this, T("Meine Daten löschen"), UiTheme.ButtonStyle.Outlined);
        _shareDelete.SetTextColor(UiTheme.Bad);
        _shareDelete.Background = UiTheme.Pressable(this, UiTheme.Surface, 22, UiTheme.Bad);
        _shareDelete.Click += (_, _) => ConfirmDeleteMyData();
        box.AddView(_shareDelete);

        box.AddView(PrivacyLink(), TopMargin(8));
#if DEBUG
        // Nur in der Debug-Version: Test-Uploads mit eigener Test-Kennung
        var debug = UiTheme.StyledButton(this, "Debug: Test-Upload …", UiTheme.ButtonStyle.Outlined);
        debug.Click += (_, _) => ShowDebugShare();
        box.AddView(debug, TopMargin(8));
#endif

        RenderShareSetting();
        return box;
    }

    private void RenderShareSetting()
    {
        if (_shareInfo is null) return;
        bool on = SohShareClient.IsOptedIn(this);
        if (_shareSwitch is not null && _shareSwitch.Checked != on) _shareSwitch.Checked = on;
        var id = GetSharedPreferences("upmiigo", Android.Content.FileCreationMode.Private)!.GetString("shareId", null);
        var last = SohShareClient.LastUploadUtc(this);
        _shareInfo.Text =
            T("Gesendet wird nur bei geöffneter App: höchstens einmal am Tag, wenn sich ein Wert geändert hat, sonst einmal pro Woche.") + "\n" +
            (last is { } t ? Tf("Zuletzt gesendet: {0}.", Fmt(t)) : T("Bisher nichts gesendet.")) +
            (id is null ? "" : Tf("\nDeine anonyme Kennung: {0}", id));
        RenderYearSetting();
        if (_shareDelete is not null)
        {
            bool canDelete = id is not null;
            _shareDelete.Enabled = canDelete;
            UiTheme.SetEnabledVisual(_shareDelete, canDelete);
        }
    }

    // ---------------------------------------------------------------- Fahrzeugjahr (freiwillig)

    private bool CompareColorByYear
    {
        get => GetSharedPreferences("upmiigo", Android.Content.FileCreationMode.Private)!.GetBoolean("compareColorByYear", false);
        set => GetSharedPreferences("upmiigo", Android.Content.FileCreationMode.Private)!.Edit()!.PutBoolean("compareColorByYear", value)!.Apply();
    }

    private bool CompareShowTrend
    {
        get => GetSharedPreferences("upmiigo", Android.Content.FileCreationMode.Private)!.GetBoolean("compareShowTrend", false);
        set => GetSharedPreferences("upmiigo", Android.Content.FileCreationMode.Private)!.Edit()!.PutBoolean("compareShowTrend", value)!.Apply();
    }

    private TextView TrendInfo()
    {
        var tv = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        tv.Gravity = GravityFlags.Center;
        tv.SetPadding(0, Dp(4), 0, 0);
        return tv;
    }

    /// <summary>Steigung und Bestimmtheitsmaß unter dem Diagramm, nur bei eingeschalteter Trendlinie.</summary>
    private static void RenderTrendInfo(TextView tv, SohScatterView chart)
    {
        tv.Visibility = chart.ShowTrend ? ViewStates.Visible : ViewStates.Gone;
        tv.Text = chart.Trend is { } t
            ? Tf("Trend: {0} %p je 10.000 km (R² = {1})", t.SlopePer10000Km.ToString("+0.0;−0.0;0.0", De), t.R2.ToString("0.00", De))
            : Tf("Trend erst ab {0} Fahrzeugen und {1} Tkm km-Stand-Spanne", SohTrend.MinPoints, SohTrend.MinKmSpan / 1000);
    }

    /// <summary>Legende der Jahresfarben als eine Zeile mit farbigen Punkten.</summary>
    private TextView YearLegend()
    {
        var sb = new SpannableStringBuilder();
        void Add(string label, Color c)
        {
            if (sb.Length() > 0) sb.Append("   ");
            int start = sb.Length();
            sb.Append("●");
            sb.SetSpan(new ForegroundColorSpan(c), start, start + 1, SpanTypes.ExclusiveExclusive);
            sb.Append(" " + label);
        }
        foreach (var g in SohScatterView.YearGroups) Add(g.Label, g.Color);
        Add(T("unbekannt"), SohScatterView.UnknownYearColor);
        var tv = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        tv.TextFormatted = sb;
        tv.Gravity = GravityFlags.Center;
        tv.SetPadding(0, Dp(4), 0, 0);
        return tv;
    }

    private View BuildYearSetting()
    {
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        box.AddView(SettingSwitch(T("Fahrzeugjahr mitsenden"),
            T("Nur das Jahr, damit der Vergleich das Alter zeigen kann. Die FIN bleibt auf dem Handy."),
            SohShareClient.ShareYearEnabled(this), on => SohShareClient.SetShareYearEnabled(this, on),
            sw => _shareYearSwitch = sw));

        var label = UiTheme.Text(this, 14, UiTheme.TextPrimary);
        label.Text = T("Erstzulassung (Jahr, freiwillig)");
        box.AddView(label, TopMargin(6));

        _regYearInput = new EditText(this)
        {
            InputType = Android.Text.InputTypes.ClassNumber,
        };
        _regYearInput.SetFilters([new InputFilterLengthFilter(4)]);
        _regYearInput.SetSingleLine(true);
        _regYearInput.TextChanged += (_, _) =>
        {
            if (_yearInputUpdating || _regYearInput is null) return;
            var txt = _regYearInput.Text?.Trim() ?? "";
            if (txt.Length == 0) SohShareClient.SetRegistrationYear(this, null);
            else if (txt.Length == 4 && int.TryParse(txt, out int y) && SohShare.IsPlausibleYear(y, DateTime.UtcNow))
                SohShareClient.SetRegistrationYear(this, y);
            RenderYearSetting();
        };
        box.AddView(_regYearInput);

        _yearInfo = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        _yearInfo.SetLineSpacing(0, 1.15f);
        box.AddView(_yearInfo);
        RenderYearSetting();
        return box;
    }

    private void RenderYearSetting()
    {
        if (_regYearInput is null || _yearInfo is null) return;
        bool on = SohShareClient.ShareYearEnabled(this);
        if (_shareYearSwitch is not null && _shareYearSwitch.Checked != on) _shareYearSwitch.Checked = on;
        _regYearInput.Enabled = on;

        var reg = SohShareClient.RegistrationYear(this);
        var vin = SohShareClient.VinModelYear(this);
        var txt = _regYearInput.Text?.Trim() ?? "";
        if (!_regYearInput.HasFocus && txt != (reg?.ToString() ?? ""))
        {
            _yearInputUpdating = true;
            _regYearInput.Text = reg?.ToString() ?? "";
            _yearInputUpdating = false;
            txt = _regYearInput.Text?.Trim() ?? "";
        }
        _regYearInput.Hint = vin is { } v ? Tf("{0} (Modelljahr aus der FIN)", v) : T("z. B. 2021");

        bool invalid = txt.Length > 0 && !(txt.Length == 4 && int.TryParse(txt, out int ty) && SohShare.IsPlausibleYear(ty, DateTime.UtcNow));
        var share = SohShareClient.YearToShare(this);
        _yearInfo.SetTextColor(invalid ? UiTheme.Bad : UiTheme.TextSecondary);
        _yearInfo.Text = invalid
            ? Tf("Bitte ein Jahr von {0} bis {1} eingeben.", SohShare.MinYear, SohShare.MaxYear(DateTime.UtcNow))
            : !on ? T("Es wird kein Fahrzeugjahr gesendet.")
            : share is null ? T("Noch kein Jahr bekannt. Es wird gelesen, sobald die App mit dem Auto verbunden ist, oder du trägst es hier ein.")
            : reg is not null ? Tf("Gesendet wird: {0} (Erstzulassung).", share)
            : Tf("Gesendet wird: {0} (Modelljahr aus der FIN). Du kannst stattdessen die Erstzulassung eintragen.", share);
    }

    private void ConfirmDeleteMyData()
    {
        new AlertDialog.Builder(this)
            .SetTitle(T("Meine Daten löschen?"))!
            .SetMessage(T("Dein Eintrag wird vom Server gelöscht und der Vergleich ausgeschaltet. " +
                        "Deine Messdaten auf dem Handy bleiben erhalten."))!
            .SetPositiveButton(T("Löschen"), async (_, _) =>
            {
                SetStatus(T("Lösche Daten auf dem Server …"));
                var err = await SohShareClient.DeleteMyDataAsync(this);
                SetStatus(err ?? T("Deine Daten wurden vom Server gelöscht."));
                RenderShareSetting();
                if (_currentPage == Page.Soh) RenderCompare();
            })!
            .SetNegativeButton(T("Abbrechen"), (_, _) => { })!
            .Show();
    }

    // ---------------------------------------------------------------- Datenschutzhinweis

    private TextView PrivacyLink()
    {
        var link = UiTheme.Text(this, 13, UiTheme.Primary, bold: true);
        link.Text = T("Datenschutzhinweis");
        link.PaintFlags |= PaintFlags.UnderlineText;
        link.Click += (_, _) => ShowPrivacy();
        return link;
    }

    private void ShowPrivacy()
    {
        string text;
        try
        {
            using var s = OpenLocalizedAsset("datenschutz.txt");
            using var r = new StreamReader(s);
            text = r.ReadToEnd().Trim();
        }
        catch (Exception) { text = T("(Assets/datenschutz.txt nicht gefunden)"); }

        var tv = UiTheme.Text(this, 14, UiTheme.TextPrimary);
        tv.Text = text;
        tv.SetLineSpacing(0, 1.15f);
        tv.SetTextIsSelectable(true);
        tv.SetPadding(Dp(24), Dp(12), Dp(24), Dp(12));
        var scroll = new ScrollView(this);
        scroll.AddView(tv);
        new AlertDialog.Builder(this)
            .SetTitle(T("Datenschutz"))!
            .SetView(scroll)!
            .SetPositiveButton(T("Schließen"), (_, _) => { })!
            .Show();
    }

    /// <summary>Anklickbarer Text im Dialog, der eine Aktion statt eines Links auslöst.</summary>
    private sealed class ActionSpan(Action action) : ClickableSpan
    {
        public override void OnClick(View widget) => action();
    }
}
