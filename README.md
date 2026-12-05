# GitHub Updater

Windows-App, die VST3-Plug-ins aus GitHub Actions herunterlädt und installiert. Sie sucht unter den letzten zehn erfolgreichen Actions-Runs aller Branches (ohne Forks) nach einem installierbaren Windows-x64-Build.

## Starten

1. [VST3-Installer.exe herunterladen](../../raw/main/dist/VST3-Installer.exe).
2. GitHub CLI installieren, falls es fehlt, mit `winget install --id GitHub.cli -e`.
3. Die EXE öffnen, die Windows-Abfrage bestätigen und bei Bedarf **Bei GitHub anmelden** wählen.
4. Je einen GitHub-Repo-Link pro Zeile einfügen und **Installieren** klicken.

Die App arbeitet die Links nacheinander ab. Fehler erscheinen pro Repo im Statusfeld. Ableton Live muss zum Installieren geschlossen sein. Die App schreibt in den VST3-Systemordner `C:\Program Files\Common Files\VST3`.

Die **Repo-Übersicht** speichert alle bisher gewählten Repos. Mit **Strg+Klick** lassen sich mehrere auswählen. Die letzten fünf stehen zusätzlich im Hauptfenster.

### Updates per Namenssuche

Im Tab **Updates** einen Text eingeben, z. B. `dvd`. Die App sucht alle eigenen Repos, deren Name diesen Text enthält (Groß-/Kleinschreibung egal), und prüft jeden gegen den neuesten erfolgreichen Actions-Build aller Branches (ohne Forks).

- **Update verfügbar**: der neueste Build ist nicht der installierte. Diese Repos sind vorausgewählt.
- **Aktuell**: der installierte Build entspricht dem neuesten.
- **Nicht installiert**: noch kein Build über diese App installiert (oder vor diesem Update installiert).

**Ausgewählte aktualisieren** installiert die angehakten Repos nacheinander und ersetzt die VST3s im Systemordner. Der installierte Stand wird in `%LOCALAPPDATA%\GitHubVST3Installer\installed-builds.json` gemerkt. Ableton Live muss auch dafür geschlossen sein.

## Bauen

Unter Windows mit Windows PowerShell und dem .NET-Framework-Compiler:

```powershell
powershell.exe -NoProfile -File .\build.ps1
```

Die EXE landet unter `build\VST3-Installer.exe`. Der PowerShell-Installer wird als Ressource eingebettet und braucht beim Start keine separate Skriptdatei.
