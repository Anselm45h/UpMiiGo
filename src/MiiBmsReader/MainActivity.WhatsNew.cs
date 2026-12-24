using Android.Content;
using Android.Views;
using AlertDialog = Android.App.AlertDialog;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>
/// „Neue Funktionen“: einmal nach jedem Update als Popup, danach unter Einstellungen → „Über diese App“.
/// Inhalt: <see cref="WhatsNew.Releases"/>.
/// </summary>
public partial class MainActivity
{
    private const string WhatsNewSeenKey = "whatsNewSeenVersion";
#if PLAYSTORE
    private const bool IsPlayBuild = true;
#else
    private const bool IsPlayBuild = false;
#endif

    private bool _whatsNewOpen;
    /// <summary>Weitere Popups beim Start, die auf das Schließen von „Neue Funktionen“ warten.</summary>
    private readonly List<Action> _afterWhatsNew = [];

    /// <summary>Beim Start: nach einem Update die neuen Funktionen zeigen. Nicht gleichzeitig mit der SOH-Vergleich-Frage.</summary>
    private void MaybeShowWhatsNew()
    {
        if (IsFinishing || IsDestroyed) return;
        var prefs = GetSharedPreferences("upmiigo", FileCreationMode.Private)!;
        var installed = InstalledVersionName();
        var seen = prefs.GetString(WhatsNewSeenKey, null);
        if (seen == installed || WhatsNew.ParseVersion(installed) is null) return;

        void MarkSeen() => prefs.Edit()!.PutString(WhatsNewSeenKey, installed)!.Apply();

        var news = WhatsNew.Pending(WhatsNew.Releases, seen, installed, IsFreshInstall(), IsPlayBuild);
        if (news.Count == 0) { MarkSeen(); return; }
        if (SohShareClient.ShouldAsk(this)) return; // Popup kommt beim nächsten Start
        // Erst beim Schließen merken: Wird die App vorher beendet, kommt die Meldung noch einmal
        ShowWhatsNew(news, MarkSeen);
    }

    /// <summary>Neu installiert und seitdem nie aktualisiert?</summary>
    private bool IsFreshInstall()
    {
        try
        {
#pragma warning disable CS0618, CA1422
            var pi = PackageManager!.GetPackageInfo(PackageName!, 0)!;
#pragma warning restore CS0618, CA1422
            return pi.FirstInstallTime == pi.LastUpdateTime;
        }
        catch (Exception) { return true; } // im Zweifel keine Meldung
    }

    /// <summary>Sofort ausführen, oder erst nach dem Schließen von „Neue Funktionen“ (keine Popups übereinander).</summary>
    private void AfterWhatsNew(Action action)
    {
        if (_whatsNewOpen) _afterWhatsNew.Add(action);
        else action();
    }

    private void ShowWhatsNew(IReadOnlyList<WhatsNewRelease> releases, Action? closed = null)
    {
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        list.SetPadding(Dp(24), Dp(12), Dp(24), Dp(4));
        foreach (var release in releases)
        {
            var version = UiTheme.Text(this, 13, UiTheme.TextSecondary, bold: true);
            version.Text = T("Version ") + release.Version;
            list.AddView(version, TopMargin(4));
            foreach (var item in release.Items) list.AddView(WhatsNewRow(item), TopMargin(10));
            list.AddView(new View(this), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(12)));
        }
        var scroll = new ScrollView(this);
        scroll.AddView(list);

        var dialog = new AlertDialog.Builder(this)
            .SetTitle(T("Neue Funktionen"))!
            .SetView(scroll)!
            .SetPositiveButton("OK", (_, _) => { })!
            .Create()!;
        dialog.DismissEvent += (_, _) =>
        {
            _whatsNewOpen = false;
            closed?.Invoke();
            var waiting = _afterWhatsNew.ToList();
            _afterWhatsNew.Clear();
            if (IsFinishing || IsDestroyed) return;
            foreach (var action in waiting) action();
        };
        _whatsNewOpen = true;
        dialog.Show();
    }

    private View WhatsNewRow(WhatsNewItem item)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };

        var icon = new TextView(this) { Text = item.Icon, Gravity = GravityFlags.Center };
        icon.SetTextSize(Android.Util.ComplexUnitType.Sp, 20);
        icon.Background = UiTheme.Rounded(this, UiTheme.PrimarySoft, 22);
        icon.ImportantForAccessibility = ImportantForAccessibility.No;
        row.AddView(icon, new LinearLayout.LayoutParams(Dp(44), Dp(44)) { RightMargin = Dp(12) });

        var texts = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var title = UiTheme.Text(this, 15, UiTheme.TextPrimary, bold: true);
        title.Text = T(item.Title);
        texts.AddView(title);
        var text = UiTheme.Text(this, 14, UiTheme.TextPrimary);
        text.Text = T(item.Text);
        text.SetLineSpacing(0, 1.15f);
        texts.AddView(text, TopMargin(2));
        row.AddView(texts, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        return row;
    }

    /// <summary>Knopf „Neue Funktionen“ in den Einstellungen. Null, solange es für diese Version nichts zu zeigen gibt.</summary>
    private View? BuildWhatsNewSetting()
    {
        var all = WhatsNew.UpTo(WhatsNew.Releases, InstalledVersionName(), IsPlayBuild);
        if (all.Count == 0) return null;
        var button = UiTheme.StyledButton(this, T("Neue Funktionen"), UiTheme.ButtonStyle.Outlined);
        button.Click += (_, _) => ShowWhatsNew(all);
        return button;
    }
}
