# Veröffentlichung im Microsoft Store

## Einmalig

1. **Entwicklerkonto** im [Partner Center](https://partner.microsoft.com/dashboard) anlegen.
2. **Neue App anlegen und Namen reservieren.** Zuerst „Mein Backup“, danach unter *Produktverwaltung > App-Namen verwalten* die Namen der anderen Sprachen:

   | Sprache | Name |
   | --- | --- |
   | Deutsch | Mein Backup |
   | Englisch | My Local Backup |
   | Spanisch | Mi Backup |
   | Französisch | Mon Backup |
   | Italienisch | Il mio Backup |
   | Portugiesisch (Brasilien) | Meu Backup |

   Ist ein Name vergeben: neuen Namen in `packaging/Strings/<sprache>/Resources.resw`, in `src/LocalBackup.App/Languages/<sprache>.json` und in `store/<sprache>/listing.md` eintragen.
3. **Produktidentität übernehmen.** Unter *Produktverwaltung > Produktidentität* stehen drei Werte. Sie gehören in `packaging/identity.json`: `Name`, `Publisher`, `PublisherDisplayName`. Ohne sie lehnt der Store das Paket ab.

## Jede Version

1. Paket bauen: `powershell -ExecutionPolicy Bypass -File packaging\build-msix.ps1`
2. `artifacts\MeinBackup_<version>.msixbundle` hochladen. Signieren übernimmt der Store.
3. Für jede Sprache Text und Bilder aus dem passenden Ordner hier eintragen.

Ab der zweiten Veröffentlichung vorher die Version in `Directory.Build.props` erhöhen.

## Angaben für alle Sprachen

- **Preis:** kostenlos (eine Pro-Version als Add-on lässt sich später ergänzen, deshalb steht in den Texten nichts zum Preis)
- **Kategorie:** Dienstprogramme + Tools, Unterkategorie Sichern + Verwalten
- **Datenschutzrichtlinie:** als Text eintragen, Inhalt aus `PRIVACY.md` mit Anbieter und Kontaktadresse
- **Support:** Kontaktdaten aus dem Entwicklerkonto
- **Store-Logos:** `Poster-720x1080.png` aus dem Sprachordner, `StoreLogo-1080.png` und `StoreLogo-300.png`
- **Begründung für `runFullTrust`:**

  > This is a WPF desktop app. It copies user-selected folders to a local drive or a shared folder in the home network, looks for such devices while the user chooses a drive, lets Windows store the sign-in for them, reads drive information to avoid backing up to the same physical disk, and shows a notification area icon. It runs winget to list installed programs and, on request, to reinstall them after a reinstallation of Windows. It needs no administrator rights.

- **Hinweis für die Prüfer:**

  > The app needs a second drive (second hard drive, external drive, USB stick or a shared network folder) to create a backup. No account is required. To try it: select folders, click "Next", choose the drive, click "Start backup".
