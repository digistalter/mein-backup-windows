# Mein Backup für Windows

Automatisches Backup für Windows, auch mit lokalem Konto. Sichert deine Ordner jeden Tag auf eine zweite Festplatte, eine externe Festplatte, einen USB-Stick oder ein Netzlaufwerk (NAS, FRITZ!Box, anderer PC). Ohne Cloud.

*English version: [README.en.md](README.en.md)*

![Übersicht](store/de/3-overview.png)

## Was die App macht

- **Einrichtung in zwei Schritten:** Ordner auswählen, Laufwerk und Uhrzeit festlegen, fertig.
- **Kopiert nur Unterschiede:** neue und geänderte Dateien, erkannt an Größe und Änderungsdatum.
- **Prüft jede Kopie:** Jede geschriebene Datei wird vom Laufwerk zurückgelesen und verglichen. Zusätzlich vergleicht die App bei jedem Lauf einen Teil der älteren Kopien mit dem Original und ersetzt beschädigte.
- **30 Tage Sicherheitsnetz:** Gelöschte Dateien und alte Versionen bleiben 30 Tage erhalten.
- **Läuft von allein:** startet mit Windows, holt verpasste Sicherungen nach und setzt unterbrochene fort.
- **Oder nur von Hand:** Der Zeitplan lässt sich abschalten. Die App erinnert dann nach 14 Tagen ohne Sicherung.
- **Mehrere PCs, ein Netzlaufwerk:** Jeder PC bekommt seinen eigenen Ordner. Ist das Gerät nicht erreichbar, wird die Sicherung nachgeholt.
- **Neuer PC:** erkennt ein vorhandenes Backup und bringt alle Dateien an ihren Platz zurück.
- **Programmliste:** merkt sich installierte Programme und installiert sie nach einer Neuinstallation auf Wunsch über winget, den Paketdienst von Windows.
- **Kein eigenes Format:** Das Backup besteht aus normalen Dateien und ist auch ohne die App lesbar.

Sprachen: Deutsch, Englisch, Spanisch, Französisch, Italienisch, Portugiesisch (Brasilien). Die App richtet sich nach der Sprache von Windows.

## Aufbau des Backups

```
E:\Backup\MEIN-PC\
  backup.json                          Beschreibung: welcher PC, welche Ordner, wann zuletzt, welche Programme
  Dateien\Bilder\...                   aktueller Stand
  Geloescht\2026-12-27_20-00-00\
    geloescht\Bilder\...               im Original gelöscht
    version\Dokumente\...              frühere Fassung einer geänderten Datei
```

## Was nicht gesichert wird

- Dateien, die nur in der Cloud liegen (zum Beispiel OneDrive „Bei Bedarf“). Sie stehen als übersprungen im Verlauf.
- Leere Ordner, Verknüpfungspunkte (Junctions), `desktop.ini`, `Thumbs.db` und Office-Sperrdateien (`~$...`).
- Dateien, die ein Programm gerade exklusiv geöffnet hat. Sie kommen beim nächsten Lauf dran.
- Windows und die Programme selbst (nur ihre Liste, ohne Store-Apps, Einstellungen und Lizenzen).
- „Alles Weitere“ lässt `AppData` und Zwischenspeicher von Entwicklerwerkzeugen aus (`.nuget`, `.cache`, `.gradle`, `.m2`, `.npm`).
- Dateien, deren Name auf einen Punkt oder ein Leerzeichen endet. Windows kann sie nicht normal öffnen, die App meldet sie.

Das Backup ist nicht verschlüsselt. Wer das Laufwerk hat, kann die Dateien lesen.

## Selbst bauen

Benötigt Windows 10 (2004) oder neuer und das [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet test tests\LocalBackup.Tests
dotnet run --project src\LocalBackup.App
```

Ausprobieren, ohne echte Dateien anzufassen:

```powershell
powershell -ExecutionPolicy Bypass -File tools\make-demo.ps1 -Path C:\Temp\demo
dotnet run --project src\LocalBackup.App -- --demo C:\Temp\demo
```

| Ordner | Inhalt |
| --- | --- |
| `src/LocalBackup.Core` | Abgleich, Wiederherstellung, Zeitplan. Ohne Oberfläche, vollständig testbar. |
| `src/LocalBackup.App` | Oberfläche (WPF) |
| `src/LocalBackup.App/Languages` | Übersetzungen, eine JSON-Datei je Sprache. Der deutsche Text ist der Schlüssel. |
| `tests` | Tests |
| `packaging` | Paket für den Microsoft Store |
| `store` | Texte und Bilder für den Microsoft Store, siehe [store/README.md](store/README.md) |
| `tools` | Icons und Demo-Daten erzeugen |

## Mitmachen

Fehlerberichte und Pull Requests sind willkommen. Änderungen am Kern brauchen einen Test: Diese App darf keine Dateien verlieren.

## Lizenz

[MIT](LICENSE). Hinweise zum Datenschutz: [PRIVACY.md](PRIVACY.md).
