using System.Reflection;
using Android.Views;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>Seite „Einstellungen“: App-Einstellungen, eigener Infotext, Versionshinweise.</summary>
public partial class MainActivity
{
    private TextView _versions = null!;

    private View BuildSettingsPage()
    {
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };

        page.AddView(UiTheme.SectionTitle(this, T("Einstellungen")));
        var card = UiTheme.Card(this);
        card.AddView(SettingSwitch(T("Bildschirm eingeschaltet lassen"),
            T("Verhindert, dass sich das Display während der Diagnose abschaltet."),
            AppSession.KeepScreenOn, on =>
            {
                AppSession.KeepScreenOn = on;
                AppSession.SaveSettings(this);
                ApplyKeepScreenOn();
            }));
        card.AddView(Divider());
        card.AddView(BuildLiveIntervalSetting());
        card.AddView(Divider());
        card.AddView(SettingSwitch(T("CSV für deutsches Excel"),
            T("Semikolon und Dezimalkomma, Ortszeit. Aus: Komma, Dezimalpunkt, UTC."),
            AppSession.CsvExcelGerman, on =>
            {
                AppSession.CsvExcelGerman = on;
                AppSession.SaveSettings(this);
            }));
        card.AddView(Divider());
        card.AddView(BuildBatterySetting());
        card.AddView(Divider());
        card.AddView(BuildSohSetting());
        card.AddView(Divider());
        card.AddView(BuildChargeSetting());
        card.AddView(Divider());
        card.AddView(SettingSwitch(T("Automatik-Modus"),
            T("Verbindet beim Öffnen der App sofort mit dem gespeicherten Adapter (und versucht es weiter, bis es klappt) und schaltet Ladelog im Hintergrund, automatische Fahrterkennung und SOH-Erfassung ein."),
            AppSession.AutoMode, SetAutoMode, sw => _autoModeSwitch = sw));
        var bgCheck = UiTheme.StyledButton(this, T("Hintergrundbetrieb prüfen"), UiTheme.ButtonStyle.Outlined);
        bgCheck.Click += (_, _) => ShowBackgroundCheck();
        card.AddView(bgCheck, TopMargin(4));
        card.AddView(Divider());
        card.AddView(SettingSwitch(T("Fahrten automatisch aufzeichnen"),
            T("Startet die Aufzeichnung, sobald das Auto fährt (mind. 5 km/h). Bei verbundener App wird alle 5 s geprüft, " +
              "bei geschlossener App jede Minute über den Hintergrunddienst (dauerhafte Benachrichtigung; der Adapter muss stecken). " +
              "Im Hintergrund gestartet erlaubt Android oft kein GPS, dann werden nur Fahrzeugdaten aufgezeichnet. " +
              "Die Aufzeichnung endet von selbst, wenn das Auto 3 Minuten nicht mehr antwortet oder 10 Minuten steht."),
            AppSession.AutoTrip, on =>
            {
                AppSession.AutoTrip = on;
                AppSession.SaveSettings(this);
                SohCapture.Apply(this);
                if (on) AskIgnoreBatteryOptimizations();
            }, sw => _autoTripSwitch = sw));
        card.AddView(Divider());
        card.AddView(SettingSwitch(T("Expertenmodus"),
            T("Zeigt den Reiter „Log“ mit dem Verbindungsprotokoll und eigenen Befehlen an den Adapter. Nur für Fachleute."),
            AppSession.ExpertMode, on =>
            {
                AppSession.ExpertMode = on;
                AppSession.SaveSettings(this);
                ApplyExpertMode();
            }));
        card.AddView(Divider());
        card.AddView(SettingSwitch(T("Verbindungsalarm (Debug)"),
            T("Vibriert beim Verbinden zweimal und beim Trennen einmal kurz und zeigt bei jeder Verbindungsänderung eine Benachrichtigung."),
            AppSession.DebugLinkAlerts, on =>
            {
                AppSession.DebugLinkAlerts = on;
                AppSession.SaveSettings(this);
                if (!on) LinkAlerts.Clear(this);
                LinkAlerts.TestVibrate(this, on); // an: 2x kurz (Verbinden), aus: 1x kurz (Trennen)
            }));
        page.AddView(card);

        page.AddView(UiTheme.SectionTitle(this, T("Benachrichtigungen")));
        page.AddView(BuildNotificationSettings());

        page.AddView(UiTheme.SectionTitle(this, T("Anonymer SOH-Vergleich")));
        var share = UiTheme.Card(this);
        share.AddView(BuildShareSetting());
        page.AddView(share);

        page.AddView(UiTheme.SectionTitle(this, T("Darstellung")));
        page.AddView(BuildAppearanceSettings());

        page.AddView(UiTheme.SectionTitle(this, T("Fahrzeug")));
        page.AddView(BuildVehicleSettings());

        page.AddView(UiTheme.SectionTitle(this, T("OBD-Adapter")));
        page.AddView(BuildAdapterSettings());

        page.AddView(UiTheme.SectionTitle(this, T("Über diese App")));
        var info = UiTheme.Card(this);
        var version = UiTheme.Text(this, 14, UiTheme.TextPrimary, bold: true);
        version.Text = T("Version ") + AppVersion();
        version.SetTextIsSelectable(true);
        version.SetPadding(0, 0, 0, Dp(6));
        info.AddView(version);
        if (BuildWhatsNewSetting() is { } whatsNew) info.AddView(whatsNew, TopMargin(4));
#if !PLAYSTORE // Play-Version bekommt Updates nur über Google Play
        info.AddView(BuildUpdateSetting()); // „Auf Update prüfen“ + Status + „Zum Download“
#endif
        var custom = UiTheme.Text(this, 14, UiTheme.TextPrimary);
        custom.Text = ReadInfoText();
        custom.SetTextIsSelectable(true);
        info.AddView(custom);
        info.AddView(BuildContactSetting(), TopMargin(12));
        page.AddView(info);

        page.AddView(UiTheme.SectionTitle(this, T("Versionen und Lizenzen")));
        var ver = UiTheme.Card(this);
        _versions = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        _versions.SetTextIsSelectable(true);
        _versions.SetLineSpacing(0, 1.2f);
        ver.AddView(_versions);
        page.AddView(ver);

        return page;
    }

    private TextView _adapterInfo = null!;

    private View BuildAdapterSettings()
    {
        var card = UiTheme.Card(this);
        var kinds = new[] { AdapterKind.Auto, AdapterKind.Classic, AdapterKind.Ble };
        var sp = MakeSpinner(kinds.Select(AdapterConnector.KindLabel));
        sp.SetSelection(Math.Max(0, Array.IndexOf(kinds, AppSession.AdapterKind)));
        sp.ItemSelected += (_, e) =>
        {
            if (kinds[e.Position] == AppSession.AdapterKind) return;
            AppSession.AdapterKind = kinds[e.Position];
            AppSession.SaveSettings(this);
            RenderAdapterInfo();
        };
        card.AddView(LabeledRow(T("Adapterart"), sp));

        _adapterInfo = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        _adapterInfo.SetLineSpacing(0, 1.15f);
        _adapterInfo.SetPadding(0, Dp(6), 0, Dp(8));
        card.AddView(_adapterInfo);
        card.AddView(AdapterHelpLink());

        var forget = UiTheme.StyledButton(this, T("Gespeicherten Adapter vergessen"), UiTheme.ButtonStyle.Outlined);
        forget.Click += (_, _) =>
        {
            AdapterConnector.Forget(this);
            RenderAdapterInfo();
        };
        card.AddView(forget);
        RenderAdapterInfo();
        return card;
    }

    private void RenderAdapterInfo()
    {
        var last = AppSession.AdapterAddress is null
            ? T("Noch kein Adapter gespeichert.")
            : Tf("Gespeichert: {0} ({1}). " +
              "Wird beim Verbinden und von der Hintergrund-Erfassung zuerst verwendet.", AppSession.AdapterName ?? AppSession.AdapterAddress, (AppSession.AdapterIsBle ? "BLE" : "Classic"));
        _adapterInfo.Text =
            T("Automatisch: erst der gespeicherte Adapter, sonst gekoppelte Classic-Adapter (OBDLink LX) " +
            "und eine kurze Suche nach Bluetooth-LE-Adaptern (Veepeak OBDCheck BLE+ u. a.). " +
            "BLE-Adapter werden nicht in den Android-Einstellungen gekoppelt.\n") + last;
    }

    /// <summary>Wie oft der Live-Modus die Übersicht abfragt.</summary>
    private View BuildLiveIntervalSetting()
    {
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var choices = AppSession.LiveIntervalChoices;
        var sp = MakeSpinner(choices.Select(v => v == 1 ? T("jede Sekunde") : Tf("alle {0} Sekunden", v)));
        sp.SetSelection(Math.Max(0, Array.IndexOf(choices, AppSession.LiveIntervalSeconds)));
        sp.ItemSelected += (_, e) =>
        {
            if (choices[e.Position] == AppSession.LiveIntervalSeconds) return;
            AppSession.LiveIntervalSeconds = choices[e.Position];
            AppSession.SaveSettings(this);
        };
        box.AddView(LabeledRow(T("Live-Aktualisierung"), sp));
        var hint = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        hint.Text = T("Der Live-Modus liest die Übersicht (SoC, Leistung, Spannung, Strom, Temperatur, Zelle min/max). " +
                      "Alle 84 Zellen liest der Knopf „Zellen auslesen“ – auch während Live läuft.");
        hint.SetLineSpacing(0, 1.15f);
        hint.SetPadding(0, Dp(4), 0, Dp(4));
        box.AddView(hint);
        return box;
    }

    private void ApplyKeepScreenOn()
    {
        if (AppSession.KeepScreenOn) Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        else Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
    }

    private Switch? _autoModeSwitch, _autoTripSwitch;
    /// <summary>True, während Schalter nur nachgeführt werden (ihre Änderungs-Handler laufen dann nicht).</summary>
    private bool _switchSync;

    private void SyncSwitch(Switch? sw, bool on)
    {
        if (sw is null || sw.Checked == on) return;
        _switchSync = true;
        try { sw.Checked = on; }
        finally { _switchSync = false; }
    }

    /// <summary>
    /// Automatik-Modus. Einschalten: Ladelog im Hintergrund, automatische Fahrterkennung und SOH-Erfassung an,
    /// Hintergrunddienst starten und sofort mit dem gespeicherten Adapter verbinden.
    /// Ausschalten: nur der Modus selbst, die einzelnen Optionen bleiben, wie sie sind.
    /// </summary>
    private void SetAutoMode(bool on)
    {
        if (!on)
        {
            AppSession.AutoMode = false;
            AppSession.SaveSettings(this);
            return;
        }
        if (!EnsurePermissions())
        {
            SetStatus(T("Bitte Bluetooth-Berechtigung erlauben und den Automatik-Modus danach erneut einschalten."));
            SyncSwitch(_autoModeSwitch, false);
            return;
        }
        AppSession.AutoMode = true;
        AppSession.ChargeBackground = true;
        AppSession.AutoTrip = true;
        AppSession.SohEnabled = true; // Prüfintervall (SohEveryMinute) bleibt unverändert
        AppSession.SaveSettings(this);
        SohCapture.Apply(this);
        SyncSwitch(_chargeBgSwitch, true);
        SyncSwitch(_autoTripSwitch, true);
        SyncSwitch(_sohSwitch, true);
        RenderChargeStatus();
        RenderSoh();
        AskIgnoreBatteryOptimizations(); // wie die einzelnen Schalter, aber nur einmal
        _autoConnectSuppressed = false;
        if (AppSession.AdapterAddress is null)
            SetStatus(T("Noch kein Adapter gespeichert – bitte einmal von Hand verbinden."));
        else
            AppSession.StartAutoConnect();
    }

    private View SettingSwitch(string title, string description, bool value, Action<bool> changed, Action<Switch>? created = null)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(0, Dp(6), 0, Dp(6));

        var texts = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var t = UiTheme.Text(this, 15, UiTheme.TextPrimary);
        t.Text = title;
        texts.AddView(t);
        var d = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        d.Text = description;
        texts.AddView(d);
        row.AddView(texts, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));

        var sw = new Switch(this) { Checked = value };
        // Akzentfarbe nur im eingeschalteten Zustand, aus = neutral
        var states = new[] { new[] { Android.Resource.Attribute.StateChecked }, Array.Empty<int>() };
        sw.ThumbTintList = new Android.Content.Res.ColorStateList(states,
            [UiTheme.Primary, UiTheme.IsDark ? UiTheme.TextSecondary : Android.Graphics.Color.Rgb(0xF5, 0xF5, 0xF5)]);
        sw.TrackTintList = new Android.Content.Res.ColorStateList(states,
            [UiTheme.WithAlpha(UiTheme.Primary, 120), UiTheme.WithAlpha(UiTheme.TextSecondary, 90)]);
        sw.CheckedChange += (_, e) => { if (!_switchSync) changed(e.IsChecked); };
        created?.Invoke(sw);
        row.AddView(sw);
        return row;
    }

    /// <summary>Sprache, Design (Hell/Dunkel/wie System) und Akzentfarbe. Änderungen bauen die Oberfläche neu auf.</summary>
    private View BuildAppearanceSettings()
    {
        var card = UiTheme.Card(this);

        // Sprache: "Wie System" + unterstützte Sprachen (Namen in der jeweiligen Sprache)
        var langs = new List<(string Code, string Name)> { ("", T("Wie System")) };
        langs.AddRange(AppLanguage.Supported);
        var spLang = MakeSpinner(langs.Select(l => l.Name));
        var curLang = AppLanguage.Choice(this);
        spLang.SetSelection(Math.Max(0, langs.FindIndex(l => l.Code == curLang)));
        spLang.ItemSelected += (_, e) =>
        {
            var code = langs[e.Position].Code;
            if (code == AppLanguage.Choice(this)) return;
            AppLanguage.SetChoice(this, code);
            // Ab Android 13 baut das System die Activity selbst neu auf
            if (!OperatingSystem.IsAndroidVersionAtLeast(33)) Recreate();
        };
        var langRow = LabeledRow(T("Sprache"), spLang);
        if (langRow.GetChildAt(0) is TextView langLabel && GetDrawable(Resource.Drawable.ic_language)?.Mutate() is { } globe)
        {
            // einfarbige Weltkugel vor „Sprache“, Farbe passend zu Hell/Dunkel
            globe.SetTint(UiTheme.TextSecondary);
            globe.SetBounds(0, 0, Dp(18), Dp(18));
            langLabel.SetCompoundDrawablesRelative(globe, null, null, null);
            langLabel.CompoundDrawablePadding = Dp(8);
        }
        card.AddView(langRow);
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            var hint = UiTheme.Text(this, 12, UiTheme.TextSecondary);
            hint.Text = T("Auch einstellbar unter Android-Einstellungen → Apps → UpMiiGo → Sprache.");
            hint.SetLineSpacing(0, 1.2f);
            hint.SetPadding(0, Dp(4), Dp(8), 0);
            card.AddView(hint);
        }
        var modes = new[] { (UiTheme.Mode.System, T("Wie System")), (UiTheme.Mode.Light, T("Hell")), (UiTheme.Mode.Dark, T("Dunkel")) };
        var spMode = MakeSpinner(modes.Select(m => m.Item2));
        spMode.SetSelection(Math.Max(0, Array.FindIndex(modes, m => m.Item1 == UiTheme.ThemeMode)));
        spMode.ItemSelected += (_, e) =>
        {
            var mode = modes[e.Position].Item1;
            if (mode == UiTheme.ThemeMode) return;
            UiTheme.Save(this, mode, UiTheme.AccentIndex);
            Recreate();
        };
        card.AddView(AppearanceGap());
        card.AddView(LabeledRow(T("Design"), spMode));

        var spAccent = MakeSpinner(UiTheme.Accents.Select(a => T(a.Name)));
        spAccent.SetSelection(UiTheme.AccentIndex);
        spAccent.ItemSelected += (_, e) =>
        {
            if (e.Position == UiTheme.AccentIndex) return;
            UiTheme.Save(this, UiTheme.ThemeMode, e.Position);
            Recreate();
        };
        card.AddView(AppearanceGap());
        card.AddView(LabeledRow(T("Akzentfarbe"), spAccent));

        // Vorschau der Akzentfarben
        var swatches = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        for (int i = 0; i < UiTheme.Accents.Length; i++)
        {
            int idx = i;
            var a = UiTheme.Accents[i];
            var dot = new View(this)
            {
                Background = UiTheme.Rounded(this, UiTheme.IsDark ? a.Dark : a.Light, 14,
                    i == UiTheme.AccentIndex ? UiTheme.TextPrimary : null)
            };
            dot.Click += (_, _) =>
            {
                if (idx == UiTheme.AccentIndex) return;
                UiTheme.Save(this, UiTheme.ThemeMode, idx);
                Recreate();
            };
            swatches.AddView(dot, new LinearLayout.LayoutParams(Dp(28), Dp(28)) { RightMargin = Dp(10) });
        }
        swatches.SetPadding(0, Dp(12), 0, Dp(4));
        card.AddView(swatches);
        return card;
    }

    /// <summary>Trennlinie mit Luft zwischen den Einträgen unter „Darstellung“.</summary>
    private View AppearanceGap()
    {
        var v = new View(this);
        v.SetBackgroundColor(UiTheme.Outline);
        v.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Dp(1)))
        {
            TopMargin = Dp(14), BottomMargin = Dp(10)
        };
        return v;
    }

    private View Divider()
    {
        var v = new View(this);
        v.SetBackgroundColor(UiTheme.Outline);
        v.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Dp(1)))
        {
            TopMargin = Dp(4), BottomMargin = Dp(4)
        };
        return v;
    }

    /// <summary>
    /// Asset in der aktiven Sprache öffnen: erst "name.&lt;sprache&gt;.ext" (z. B. datenschutz.en.txt),
    /// sonst die deutsche Grunddatei.
    /// </summary>
    private Stream OpenLocalizedAsset(string name)
    {
        if (!MiiBmsReader.Core.Loc.IsGerman)
        {
            var dot = name.LastIndexOf('.');
            var localized = name[..dot] + "." + MiiBmsReader.Core.Loc.Lang + name[dot..];
            try { return Assets!.Open(localized); } catch (Java.IO.IOException) { }
        }
        return Assets!.Open(name);
    }

    /// <summary>Eigener Text aus Assets/info.txt (im Projekt frei editierbar).</summary>
    private string ReadInfoText()
    {
        try
        {
            using var s = OpenLocalizedAsset("info.txt");
            using var r = new StreamReader(s);
            return r.ReadToEnd().Trim();
        }
        catch (Exception)
        {
            return T("(Assets/info.txt nicht gefunden)");
        }
    }

    private static string AssemblyVersion(Type t)
    {
        var a = t.Assembly;
        var v = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? a.GetName().Version?.ToString() ?? "?";
        var plus = v.IndexOf('+'); // Commit-Hash abschneiden
        return plus > 0 ? v[..plus] : v;
    }

    /// <summary>z. B. "0.1 (2026-11-21 17:20) · Build 993200" – Basis + Build-Zeit, siehe csproj.</summary>
    private string AppVersion()
    {
        try
        {
#pragma warning disable CS0618, CA1422 // einfache Variante reicht hier
            var pi = PackageManager!.GetPackageInfo(PackageName!, 0)!;
            long code = OperatingSystem.IsAndroidVersionAtLeast(28) ? pi.LongVersionCode : pi.VersionCode;
#pragma warning restore CS0618, CA1422
            return Tf("{0} · Build {1}", pi.VersionName, code);
        }
        catch (Exception) { return "?"; }
    }

    private void RenderVersions()
    {
        string appVersion = AppVersion();

        var lines = new List<string>
        {
            $"UpMiiGo {appVersion}",
            Tf("Android {0} (API {1}) · {2} {3}", Android.OS.Build.VERSION.Release, (int)Android.OS.Build.VERSION.SdkInt, Android.OS.Build.Manufacturer, Android.OS.Build.Model),
            $".NET {Environment.Version}",
            Tf("Adapter: {0}", (_elm?.AdapterInfo is { Length: > 0 } ai ? ai : T("nicht verbunden"))),
            "",
            Tf("Karte: Mapsui {0} (MIT-Lizenz)", AssemblyVersion(typeof(Mapsui.Map))),
            Tf("Grafik: SkiaSharp {0} (MIT-Lizenz)", AssemblyVersion(typeof(SkiaSharp.SKCanvas))),
            T("Kartendaten © OpenStreetMap-Mitwirkende, Lizenz ODbL (openstreetmap.org/copyright)"),
            T("Kartenkacheln: tile.openstreetmap.org"),
            "",
            T("Fahrzeugadressen und Umrechnungen: OVMS – Open Vehicle Monitoring System, vehicle_vweup (MIT-Lizenz)"),
            T("Start-/Zielort: Android-Geocoder"),
        };
        _versions.Text = string.Join("\n", lines);
    }
}
