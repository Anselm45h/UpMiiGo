namespace MiiBmsReader.Core;

/// <summary>Eine neue Funktion. Texte auf Deutsch, Übersetzung wie überall in <c>Assets/i18n</c>.</summary>
/// <param name="InPlay">Gibt es die Funktion auch in der Play-Version? (Android Auto z. B. nicht)</param>
public sealed record WhatsNewItem(string Icon, string Title, string Text, bool InPlay = true);

/// <summary>Neue Funktionen einer App-Version (Major.Minor.Patch wie <c>AppVersion</c> im csproj).</summary>
public sealed record WhatsNewRelease(string Version, IReadOnlyList<WhatsNewItem> Items);

/// <summary>
/// „Neue Funktionen“ nach einem Update. Vor jedem Release hier den Eintrag der neuen Version ergänzen
/// und die Texte in <c>Assets/i18n/en.json</c> übersetzen (die Tests prüfen beides).
/// </summary>
public static class WhatsNew
{
    /// <summary>Letzte Version ohne diese Meldung. Von dort kommt, wer noch keine gemerkte Version hat.</summary>
    public const string LastVersionWithout = "1.6.0";

    /// <summary>Neueste Version zuerst.</summary>
    public static readonly IReadOnlyList<WhatsNewRelease> Releases =
    [
        new("1.7.0",
        [
            new("✨", "Neue Funktionen auf einen Blick",
                "Nach einem Update zeigt UpMiiGo jetzt, was neu ist. Nachlesen kannst du es jederzeit unter Einstellungen → „Neue Funktionen“."),
        ]),
    ];

    /// <summary>„1.7“, „1.7.0“ oder „1.7.0 (2026-12-24 11:00)“ → 1.7.0. Null, wenn unlesbar.</summary>
    public static Version? ParseVersion(string? text)
    {
        var number = text?.Trim().Split(' ')[0];
        return Version.TryParse(number, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
    }

    /// <summary>
    /// Was nach dem Update zu zeigen ist: alle Versionen nach <paramref name="seen"/> bis einschließlich
    /// <paramref name="installed"/>, auch übersprungene. Leer bei Neuinstallation oder wenn es nichts Neues gibt.
    /// </summary>
    /// <param name="seen">Zuletzt gemerkte Version, null = noch nie gemerkt.</param>
    /// <param name="freshInstall">App neu installiert, also nicht aktualisiert.</param>
    public static IReadOnlyList<WhatsNewRelease> Pending(IEnumerable<WhatsNewRelease> releases, string? seen,
                                                         string? installed, bool freshInstall, bool play)
    {
        if (seen is null && freshInstall) return [];
        var from = ParseVersion(seen) ?? ParseVersion(LastVersionWithout)!;
        return UpTo(releases, installed, play).Where(r => ParseVersion(r.Version) > from).ToList();
    }

    /// <summary>Alle Versionen bis zur installierten (zum Nachlesen in den Einstellungen).</summary>
    public static IReadOnlyList<WhatsNewRelease> UpTo(IEnumerable<WhatsNewRelease> releases, string? installed, bool play) =>
        ParseVersion(installed) is not { } to ? [] :
        releases.Where(r => ParseVersion(r.Version) <= to)
                .Select(r => r with { Items = r.Items.Where(i => i.InPlay || !play).ToList() })
                .Where(r => r.Items.Count > 0)
                .OrderByDescending(r => ParseVersion(r.Version))
                .ToList();
}
