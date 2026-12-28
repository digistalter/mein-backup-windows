# My Backup for Windows

Automatic daily folder backup for Windows. It copies your files to a second hard drive, an external drive, a USB stick or a network drive (NAS, router, another PC). Works with a local account, without any cloud.

*Deutsche Fassung: [README.md](README.md)*

![Overview](store/en/3-overview.png)

## What it does

- **Setup in two steps:** choose folders, choose a drive and a time, done.
- **Copies only differences:** new and changed files, detected by size and modification date.
- **Checks every copy:** each written file is read back from the drive and compared. On every run the app also compares some older copies with their originals and replaces damaged ones.
- **30-day safety net:** deleted files and older versions are kept for 30 days.
- **Runs by itself:** starts with Windows, catches up on missed backups and resumes interrupted ones.
- **Or only by hand:** the schedule can be switched off. The app then reminds you after 14 days without a backup.
- **Several PCs, one network drive:** each PC gets its own folder. If the device cannot be reached, the backup catches up later.
- **New PC:** recognizes an existing backup and puts all files back where they belong.
- **Program list:** remembers installed programs and can reinstall them through winget, the Windows package manager.
- **No proprietary format:** the backup consists of normal files you can open without the app.

Languages: English, German, Spanish, French, Italian, Portuguese (Brazil). The app follows the language of Windows.

## Layout of a backup

```
E:\Backup\MY-PC\
  backup.json                       which PC, which folders, when, which programs
  Files\Pictures\...                current state
  Deleted\2026-12-27_20-00-00\
    deleted\Pictures\...            deleted in the original
    version\Documents\...           earlier version of a changed file
```

If Windows is set to German when the backup is created, the folders are called `Dateien` and `Geloescht`.

## What is not backed up

- Files that exist only in the cloud, such as OneDrive files on demand. They are listed as skipped in the history.
- Empty folders, junctions, `desktop.ini`, `Thumbs.db` and Office lock files (`~$...`).
- Files another program has opened exclusively. They follow with the next run.
- Windows and the programs themselves (only their list, without Store apps, settings and licenses).
- “Everything else” leaves out `AppData` and caches of developer tools (`.nuget`, `.cache`, `.gradle`, `.m2`, `.npm`).
- Files whose name ends with a dot or a space. Windows cannot open them normally, so the app reports them.

The backup is not encrypted. Whoever has the drive can read the files.

## Building

Requires Windows 10 (2004) or later and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet test tests\LocalBackup.Tests
dotnet run --project src\LocalBackup.App
```

To try it without touching real files:

```powershell
powershell -ExecutionPolicy Bypass -File tools\make-demo.ps1 -Path C:\Temp\demo -English
dotnet run --project src\LocalBackup.App -- --demo C:\Temp\demo --lang en
```

| Folder | Contents |
| --- | --- |
| `src/LocalBackup.Core` | Comparing, restoring, scheduling. No user interface, fully testable. |
| `src/LocalBackup.App` | User interface (WPF) |
| `src/LocalBackup.App/Languages` | Translations, one JSON file per language. The German text is the key. |
| `tests` | Tests |
| `packaging` | Package for the Microsoft Store |
| `store` | Texts and pictures for the Microsoft Store |
| `tools` | Scripts for icons and demo data |

## Contributing

Bug reports, translations and pull requests are welcome. Changes to the core need a test: this app must not lose files.

## License

[MIT](LICENSE). Privacy: [PRIVACY.md](PRIVACY.md).
