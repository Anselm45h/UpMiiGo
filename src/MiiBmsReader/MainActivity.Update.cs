using Android.Views;
using AlertDialog = Android.App.AlertDialog;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>
/// Hinweis auf eine neue App-Version von upmiigo.de (download/version.json neben der APK):
/// einmal ein Popup pro neuer Version, dazu in den Einstellungen „Auf Update prüfen“ mit Statuszeile
/// und – wenn es eine neue Version gibt – einem Knopf zur Download-Seite.
/// </summary>
public partial class MainActivity
{
    private TextView? _updateStatus;
    private Button? _updateDownload;
    private bool _updateChecking;

    /// <summary>Bei jedem Start nachsehen. Nicht gleichzeitig mit der SOH-Vergleich-Frage.</summary>
    private async void MaybeCheckUpdate()
    {
        try
        {
            var info = await UpdateChecker.CheckOnStartAsync(this);
            if (info is null) return;
            RunOnUiThread(() =>
            {
                if (IsFinishing || IsDestroyed) return;
                if (SohShareClient.ShouldAsk(this)) return; // Popup kommt beim nächsten Start
                AfterWhatsNew(() =>
                {
                    UpdateChecker.MarkAnnounced(this, info.VersionCode);
                    ShowUpdatePopup(info);
                });
            });
        }
        catch (Exception) { /* Update-Hinweis ist nie wichtig genug für einen Absturz */ }
    }

    private void ShowUpdatePopup(AppUpdateInfo info)
    {
        new AlertDialog.Builder(this)
            .SetTitle(T("Neue Version verfügbar"))!
            .SetMessage(UpdateText(info) + "\n\n" +
                        T("Du findest den Download auch jederzeit unter Einstellungen → „Auf Update prüfen“."))!
            .SetPositiveButton(T("Zum Download"), (_, _) => OpenDownload(info))!
            .SetNegativeButton(T("Später"), (_, _) => { })!
            .Show();
    }

    /// <summary>z. B. „UpMiiGo 1.3 ist verfügbar (veröffentlicht am 24.11.2026, 30,5 MB). Installiert: 1.2.“</summary>
    private string UpdateText(AppUpdateInfo info)
    {
        var details = new List<string>();
        if (info.Published is DateTime d) details.Add(Tf("veröffentlicht am {0}", DateText(d)));
        if (info.Size is long s) details.Add(Tf("{0:0.0} MB", s / 1024.0 / 1024.0));
        var text = Tf("UpMiiGo {0} ist verfügbar", info.VersionName) +
                   (details.Count > 0 ? " (" + string.Join(", ", details) + ")" : "") + ".";
        return text + " " + Tf("Installiert: {0}.", InstalledVersionName());
    }

    private string InstalledVersionName()
    {
        try
        {
#pragma warning disable CS0618, CA1422
            var name = PackageManager!.GetPackageInfo(PackageName!, 0)!.VersionName ?? "?";
#pragma warning restore CS0618, CA1422
            var paren = name.IndexOf(" (", StringComparison.Ordinal); // „1.2 (2026-11-21 17:20)“ → „1.2“
            return paren > 0 ? name[..paren] : name;
        }
        catch (Exception) { return "?"; }
    }

    private void OpenDownload(AppUpdateInfo info)
    {
        var uri = Android.Net.Uri.Parse(info.DownloadUrl(IsGerman));
        try { StartActivity(new Android.Content.Intent(Android.Content.Intent.ActionView, uri)); }
        catch (Android.Content.ActivityNotFoundException) { SetStatus(T("Kein Browser gefunden.")); }
    }

    // ---------------------------------------------------------------- Einstellungen

    /// <summary>Knopf „Auf Update prüfen“, darunter die Statuszeile und (nur bei neuer Version) „Zum Download“.</summary>
    private View BuildUpdateSetting()
    {
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        box.SetPadding(0, 0, 0, Dp(10));

        var check = UiTheme.StyledButton(this, T("Auf Update prüfen"), UiTheme.ButtonStyle.Outlined);
        check.Click += (_, _) => CheckUpdateNow();
        box.AddView(check);

        _updateStatus = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        _updateStatus.SetLineSpacing(0, 1.15f);
        box.AddView(_updateStatus, TopMargin(6));

        _updateDownload = UiTheme.StyledButton(this, T("Zum Download"), UiTheme.ButtonStyle.Filled);
        _updateDownload.Click += (_, _) =>
        {
            if (UpdateChecker.Available(this) is { } i) OpenDownload(i);
        };
        box.AddView(_updateDownload, TopMargin(6));

        UpdateChecker.Changed -= OnUpdateChanged;
        UpdateChecker.Changed += OnUpdateChanged;
        RenderUpdateStatus();
        return box;
    }

    private void OnUpdateChanged()
    {
        if (IsDestroyed) { UpdateChecker.Changed -= OnUpdateChanged; return; }
        RunOnUiThread(() => RenderUpdateStatus());
    }

    private void RenderUpdateStatus(string? overrideText = null)
    {
        if (_updateStatus is null || _updateDownload is null) return;
        var available = UpdateChecker.Available(this);
        _updateDownload.Visibility = available is null ? ViewStates.Gone : ViewStates.Visible;

        if (overrideText is not null) { _updateStatus.Text = overrideText; return; }
        if (_updateChecking) { _updateStatus.Text = T("Suche nach neuer Version …"); return; }

        var last = UpdateChecker.LastCheckUtc(this);
        var when = last is DateTime t ? Tf("Zuletzt geprüft: {0}", DateTimeText(t.ToLocalTime())) : T("Noch nicht geprüft.");
        if (available is not null)
            _updateStatus.Text = UpdateText(available) + "\n" + when;
        else if (UpdateChecker.LastInfo(this) is { } info && info.VersionCode > UpdateChecker.InstalledVersionCode(this) &&
                 !info.RunsOn(UpdateChecker.Sdk))
            _updateStatus.Text = Tf("UpMiiGo {0} ist verfügbar, braucht aber ein neueres Android (API {1}).",
                                    info.VersionName, info.MinSdk) + "\n" + when;
        else if (last is not null)
            _updateStatus.Text = T("Du hast die neueste Version.") + "\n" + when;
        else
            _updateStatus.Text = when;
    }

    private async void CheckUpdateNow()
    {
        if (_updateChecking) return;
        _updateChecking = true;
        RenderUpdateStatus();
        AppUpdateInfo? info = null;
        try { info = await UpdateChecker.CheckNowAsync(this); }
        catch (Exception) { }
        RunOnUiThread(() =>
        {
            _updateChecking = false;
            if (info is null)
                RenderUpdateStatus(T("Keine Verbindung zu upmiigo.de – bitte später erneut versuchen."));
            else
            {
                if (UpdateChecker.Available(this) is { } a) UpdateChecker.MarkAnnounced(this, a.VersionCode); // kein Popup mehr nötig
                RenderUpdateStatus();
            }
        });
    }
}
