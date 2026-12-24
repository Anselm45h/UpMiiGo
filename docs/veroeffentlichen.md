# UpMiiGo veröffentlichen: GitHub-Releases, Obtainium, eigenes F-Droid-Repo

Gilt für Version 1.6.0 und neuer. IzzyOnDroid und das offizielle F-Droid kommen nicht in Frage
(KI-Regel bei IzzyOnDroid, .NET for Android lässt sich bei F-Droid nicht aus dem Quellcode bauen).

## 1. Version festlegen

- In `src/MiiBmsReader/MiiBmsReader.csproj` nur `<AppVersion>` ändern (Major.Minor.Patch, je 0–99).
- Release-versionCode = 2.000.000 + Major·10.000 + Minor·100 + Patch (1.6.0 → 2010600, 1.6.1 → 2010601, 1.7.0 → 2010700).
- Änderungen für den Release in `fastlane/metadata/android/de-DE/changelogs/<versionCode>.txt` und `en-US/...` eintragen
  (kurz, höchstens 500 Zeichen).

- Neue Funktionen für die Meldung nach dem Update in `src/MiiBmsReader/Core/WhatsNew.cs` eintragen und in
  `Assets/i18n/en.json` übersetzen. `tests/CoreTests` schlägt fehl, wenn für eine neue Major.Minor-Version der Eintrag
  oder eine Übersetzung fehlt. Reine Fehlerbehebungen (nur Patch erhöht) brauchen keinen Eintrag.

## 2. Release-APK bauen und signieren

**Immer mit dem bisherigen Schlüssel (Zertifikat „CN=Anselm L“) signieren.** Sonst können bestehende Installationen
nicht aktualisiert werden. SHA-256 des Zertifikats:
`DD:63:B0:45:42:7A:33:B4:61:8D:7C:42:A5:46:47:83:62:EC:B6:BF:25:E4:E8:F2:AD:7F:FE:14:A4:77:1C:AD`

Variante A: Visual Studio → Archivieren (wie bisher).

Variante B: Kommandozeile (PowerShell), Passwörter nur als Umgebungsvariablen:

```powershell
$env:UPMIIGO_KEYSTORE = "C:\Pfad\zu\anselm.keystore"
$env:UPMIIGO_KEY_ALIAS = "<alias>"
$env:UPMIIGO_KEYSTORE_PASS = "<passwort>"
$env:UPMIIGO_KEY_PASS = "<passwort>"
dotnet publish src/MiiBmsReader/MiiBmsReader.csproj -c Release "-p:AndroidSdkDirectory=C:\Program Files (x86)\Android\android-sdk"
```

Ohne `UPMIIGO_KEYSTORE` wird die `-Signed.apk` nur mit dem Debug-Schlüssel signiert und taugt nicht zur Verteilung.
Nicht zwei Release-Builds gleichzeitig starten (gemeinsames `obj\Release` unter `C:\Build\MiiBmsReader`).

Prüfen: `apksigner verify --print-certs upmiigo-1.6.0.apk` muss den Fingerabdruck oben zeigen.
Die APK in `upmiigo-<version>.apk` umbenennen.

## 3. Quellcode und GitHub-Release (für Obtainium)

Einmalig:

```powershell
git init -b main
git add .
git commit -m "UpMiiGo 1.6.0"
# Leeres öffentliches Repo auf GitHub anlegen (ohne README/LICENSE), dann:
git remote add origin https://github.com/<konto>/upmiigo.git
git push -u origin main
```

Vor dem ersten Push prüfen, dass keine Keystore-Datei, keine Passwörter und keine Server-Zugangsdaten im Ordner liegen
(`.gitignore` schließt `*.keystore`, `*.jks` und `*.user` aus).

Je Version:

```powershell
git tag v1.6.0
git push origin v1.6.0
```

Dann auf GitHub unter Releases → „Draft a new release“ den Tag wählen, die signierte `upmiigo-1.6.0.apk` anhängen,
Änderungen als Text eintragen, veröffentlichen.

Nutzer fügen in **Obtainium** einfach `https://github.com/<konto>/upmiigo` hinzu und bekommen neue Releases automatisch angezeigt.

## 4. Eigenes F-Droid-Repo auf upmiigo.de

Skripte in `tools/fdroid/`. Arbeitsordner auf dem Server: `/srv/fdroid` (mit Repo-Schlüssel, nicht öffentlich),
öffentlich: `/var/www/upmiigo.de/fdroid/repo` → https://upmiigo.de/fdroid/repo.

Einmalig (PowerShell im Repo-Wurzelordner):

```powershell
powershell -ExecutionPolicy Bypass -File tools\fdroid\setup-server.ps1
```

Das installiert `fdroidserver` (Debian-Paket), legt `/srv/fdroid` mit eigenem Repo-Schlüssel an, übernimmt die
Texte/Bilder aus `fastlane/metadata/android` und gibt am Ende den Repo-Link mit Fingerabdruck aus.
Der Repo-Schlüssel (`keystore.p12` + `config.yml`, Kopie in `/root/fdroid-backup/`) signiert nur den Index.
**Zusätzlich offline sichern:** Geht er verloren, müssen alle Nutzer das Repo neu hinzufügen.

Je Version:

```powershell
powershell -ExecutionPolicy Bypass -File tools\fdroid\publish-apk.ps1 -Apk "C:\Pfad\de.upmiigo.miibmsreader-Signed.apk" -Version 1.6.0
```

Vorher in `website/index.html` und `website/en/index.html` Version und SHA-256 der APK anpassen.
Das Skript bringt die APK ins F-Droid-Repo, legt sie als `download/upmiigo-<version>.apk` samt Prüfsumme ab,
schreibt `download/version.json` (für den Update-Hinweis in der App) und aktualisiert die Webseite.
Das GitHub-Release (Tag `v<version>`, APK anhängen) legst du auf github.com von Hand an.

Nutzer fügen den Repo-Link (`https://upmiigo.de/fdroid/repo?fingerprint=…`) in F-Droid, Droid-ify oder Neo Store hinzu.
Das Webseiten-rsync schließt `fdroid` aus (siehe `website/README.md`).

## 5. Update-Hinweis in der App

`https://upmiigo.de/download/version.json` muss beim ersten Release im neuen Schema den neuen versionCode
(2010600) tragen. Sonst vergleicht der eingebaute Update-Hinweis falsch.
