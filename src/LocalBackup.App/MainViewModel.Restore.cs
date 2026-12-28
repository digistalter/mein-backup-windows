using System.IO;
using System.Windows.Input;
using LocalBackup.Core;
using static LocalBackup.App.L;

namespace LocalBackup.App;

/// <summary>A file or folder in the restore list.</summary>
public sealed class FileRow : Observable
{
    public required string Name { get; init; }
    public required string Info { get; init; }
    public required long Bytes { get; init; }
    public string Size => Text.Size(Bytes);
    public string Date { get; init; } = "";
    public string State { get; init; } = "";
    public bool Warn { get; init; }
    public bool IsFolder { get; init; }
    public required string Alias { get; init; }
    /// <summary>Path of the file, or of the folder without trailing separator.</summary>
    public required string Rel { get; init; }
    public ICommand? Open { get; init; }
    public required Action Picked { get; init; }
    private bool _on;
    public bool On { get => _on; set { if (Set(ref _on, value)) Picked(); } }
}
public sealed record DeletedRow(string Name, string Info, string Left, bool Warn, ICommand Restore);
public sealed record SavedFolder(string Name, string Info, string Glyph, string Color, string Tint, ICommand Open);

public enum RestoreTab { Current, Deleted, Programs }

public sealed partial class MainViewModel
{
    private const int MaxHits = 500;
    private Dictionary<string, ScanResult>? _index;
    private List<DeletedFile> _deleted = [];
    private string? _alias;
    private string _dir = "", _query = "";
    private RestoreTab _tab;
    private bool _loading;
    private IReadOnlyList<FileRow> _rows = [];

    public bool NeedDrive => _s.Target is null && !_s.Running;
    public bool ShowRestore => _s.Target is not null;
    public bool ShowTabs => ShowRestore && _alias is null;
    public bool AtRoot => _alias is null;
    public string RestoreTitle => _alias is null ? T("Wiederherstellen") : _dir.Length > 0 ? Path.GetFileName(_dir) : Name(_alias);
    public ICommand RestoreBack => new Command(() => { if (_alias is null) Go(Page.Home); else Up(); });
    public bool CurrentTab => ShowRestore && _tab == RestoreTab.Current;
    public bool DeletedTab => ShowRestore && _tab == RestoreTab.Deleted;
    public bool ProgramsTab => ShowRestore && _tab == RestoreTab.Programs;
    private bool Searching => _query.Trim().Length > 0;
    public bool ShowSavedFolders => CurrentTab && _alias is null && !Searching && !_loading;
    public bool ShowRows => CurrentTab && (_alias is not null || Searching) && !_loading;
    public bool NoSaved => ShowSavedFolders && SavedFolders.Count == 0;
    public string SearchHint => _alias is null ? T("Alles durchsuchen") : F($"In {RestoreTitle} suchen");
    public string Query { get => _query; set { if (Set(ref _query, value)) { BuildRows(); RaiseAll(); } } }
    public ICommand ShowCurrent => new Command(() => { _tab = RestoreTab.Current; RaiseAll(); });
    public ICommand ShowDeleted => new Command(() => { _tab = RestoreTab.Deleted; RaiseAll(); });
    public ICommand ShowPrograms => new Command(() => { _tab = RestoreTab.Programs; RaiseAll(); });
    public string DeletedLabel => Hits.Count == 0 ? string.Format(T("Gelöscht {0:N0}"), "").Trim() : F($"Gelöscht {Hits.Count:N0}");
    public bool Restoring => _s.Busy && InApp;

    // ---- The blue panel next to the list: what this is about, and the buttons for it

    private sealed record Panel(Mood Mood, string Head, string Sub, params StageButton[] Buttons);
    private Panel Side
    {
        get
        {
            if (Restoring) return new(Mood.Returning, _s.Progress is { Total: > 0 } p ? F($"{p.Done:N0} von {p.Total:N0}") : T("Wird vorbereitet"), _s.Progress is { File: { } file } ? Path.GetFileName(file) : "", new StageButton(T("Anhalten"), new Command(_s.Cancel), false));
            if (_s.EmptyDrive is not null) return new(Mood.Bad, T("Backup nicht gefunden"), F($"Auf {DriveName} fehlt der Ordner „Backup“"));
            if (_s.Target is null && _s.NetTarget is { } n) return new(Calm ? Mood.Away : Mood.Missing, F($"{n.Name} nicht erreichbar"), T("Ist das Gerät an? Bist du zu Hause?"));
            if (_s.Target is null) return new(Calm ? Mood.Away : Mood.Missing, T("Laufwerk fehlt"), F($"Schließe {DriveName} an"));
            if (_tab == RestoreTab.Programs) return ProgramsPanel;
            if (_loading || _index is null) return new(Mood.Good, T("Einen Moment"), T("Dateien werden gelesen"));
            if (_tab == RestoreTab.Deleted) return Hits.Count == 0 ? new(Mood.Good, Text.Files(0), T("Gelöschtes bleibt hier 30 Tage")) : new(Mood.Good, Text.Files(Hits.Count), T("Noch bis zu 30 Tage verfügbar"), Searching ? [] : [new StageButton(T("Alle löschen"), DeleteForever, false)]);
            if (_alias is not null || Searching)
            {
                var on = _rows.Where(r => r.On).ToList();
                return new(Mood.Good, on.Count > 0 ? F($"{on.Count:N0} ausgewählt") : _rowsHead, on.Count == 0 && _rowsNote.Length > 0 ? _rowsNote : Text.Size((on.Count > 0 ? on : _rows).Sum(r => r.Bytes)),
                    new(on.Count > 0 ? F($"{on.Count:N0} wiederherstellen") : Searching ? T("Wiederherstellen") : T("Alles wiederherstellen"), RestoreSelected), new(AllOn ? T("Auswahl aufheben") : T("Alle auswählen"), SelectAll, false));
            }
            var saved = _s.ActiveFolders.Select(_s.SavedAt).OfType<DateTimeOffset>().ToList();
            var files = _index.Values.Sum(x => x.Files.Count);
            return files == 0 ? new(Mood.Good, Text.Files(0), T("Noch nichts gesichert"))
                : new(Mood.Good, Text.Files(files), saved.Count > 0 ? F($"Stand: {Text.When(saved.Min(), _s.Now)}") : "", new StageButton(T("Alles wiederherstellen"), new Command(() => RestoreAsync(Collect([.. _index.Keys.Select(a => (a, "", true))])), () => CanChange)));
        }
    }
    public Mood RestoreMood => Side.Mood;
    public string RestoreHead => Side.Head;
    public string RestoreSub => Side.Sub;
    public IReadOnlyList<StageButton> RestoreButtons => Side.Buttons;

    private void InvalidateFiles()
    {
        if (_s.Running || _s.Busy) return;
        _index = null;
        if (InApp && _page == Page.Restore) _ = LoadFilesAsync();
        if (InApp && _page == Page.Drive) _ = MeasureBackupAsync();
    }

    private async Task LoadFilesAsync()
    {
        if (_loading || _s.Target is not { } set) return;
        if (_index is null)
        {
            _loading = true; RaiseAll();
            try
            {
                (_index, _deleted) = await Task.Run(() => (set.StoredAliases().ToDictionary(a => a, a => Scanner.Scan(Path.Combine(set.FilesDir, a)), StringComparer.OrdinalIgnoreCase), set.Deleted()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _index = []; _deleted = []; }
            finally { _loading = false; }
        }
        BuildRows();
        RaiseAll();
    }

    public IReadOnlyList<SavedFolder> SavedFolders => _index is null ? [] : [.. _index.Where(x => x.Value.Files.Count > 0).OrderBy(x => _s.Config.Folders.FindIndex(f => f.Alias.Equals(x.Key, StringComparison.OrdinalIgnoreCase)) is >= 0 and var n ? n : int.MaxValue).Select(x =>
    {
        var f = _s.Config.Folders.FirstOrDefault(f => f.Alias.Equals(x.Key, StringComparison.OrdinalIgnoreCase));
        var size = Text.Size(x.Value.Files.Values.Sum(m => m.Size));
        var (glyph, color, tint) = Look(f?.Known);
        return new SavedFolder(Name(x.Key), f is { Active: true } ? size : T("Nicht mehr gesichert"), glyph, color, tint, new Command(() => Open(x.Key, "")));
    })];

    private void Open(string alias, string dir) { _alias = alias; _dir = dir; _query = ""; Message = ""; BuildRows(); RaiseAll(); }
    private void Up()
    {
        if (_dir.Length > 0) Open(_alias!, Path.GetDirectoryName(_dir) ?? "");
        else { _alias = null; _query = ""; BuildRows(); RaiseAll(); }
    }

    public IReadOnlyList<FileRow> Rows => _rows;
    public bool NoRows => ShowRows && _rows.Count == 0;
    private string _rowsHead = "", _rowsNote = "";

    private void BuildRows()
    {
        _rows = []; _rowsHead = _rowsNote = "";
        if (_index is null) return;
        var rows = new List<FileRow>();
        if (Searching)
        {
            var q = _query.Trim();
            var hits = _index.Where(x => _alias is null || x.Key == _alias).SelectMany(x => x.Value.Files.Where(f => InDir(f.Key) && Path.GetFileName(f.Key).Contains(q, StringComparison.CurrentCultureIgnoreCase)).Select(f => (x.Key, f)))
                .OrderBy(x => Path.GetFileName(x.f.Key), StringComparer.CurrentCultureIgnoreCase).ToList();
            rows.AddRange(hits.Take(MaxHits).Select(h => File(h.Key, h.f.Key, h.f.Value, true)));
            _rowsHead = hits.Count == 1 ? T("1 Treffer") : F($"{hits.Count:N0} Treffer");
            if (hits.Count > MaxHits) _rowsNote = F($"Die ersten {MaxHits} werden gezeigt");
        }
        else if (_alias is not null && _index.TryGetValue(_alias, out var scan))
        {
            var here = scan.Files.Where(f => InDir(f.Key)).ToList();
            var start = _dir.Length == 0 ? 0 : _dir.Length + 1;
            foreach (var g in here.Where(f => f.Key.IndexOf('\\', start) >= 0).GroupBy(f => f.Key[..f.Key.IndexOf('\\', start)], StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
                rows.Add(new() { Name = Path.GetFileName(g.Key), Info = "", Bytes = g.Sum(f => f.Value.Size), IsFolder = true, Alias = _alias, Rel = g.Key, Open = new Command(() => Open(_alias!, g.Key)), Picked = SelectionChanged });
            rows.AddRange(here.Where(f => f.Key.IndexOf('\\', start) < 0).OrderBy(f => f.Key, StringComparer.CurrentCultureIgnoreCase).Select(f => File(_alias, f.Key, f.Value, false)));
            _rowsHead = Text.Files(here.Count);
        }
        _rows = rows;
    }

    private bool InDir(string rel) => _dir.Length == 0 || rel.StartsWith(_dir + "\\", StringComparison.OrdinalIgnoreCase);

    private FileRow File(string alias, string rel, FileMeta m, bool showPath)
    {
        var (state, warn) = ("", false);
        if (_s.Config.Folders.FirstOrDefault(f => f.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase))?.Resolve(_s.Pc) is { } root)
        {
            var o = new FileInfo(Path.Combine(root, rel));
            (state, warn) = !o.Exists ? (T("Gelöscht"), true) : o.Length == m.Size && FileCopy.Near(o.LastWriteTimeUtc, m.ModifiedUtc) ? ("", false) : (T("Neuer auf dem PC"), true);
        }
        return new() { Name = Path.GetFileName(rel), Info = showPath ? Path.Combine(Name(alias), Path.GetDirectoryName(rel) ?? "") : "", Bytes = m.Size, Date = m.ModifiedUtc.ToLocalTime().ToString("d", L.Culture), State = state, Warn = warn, Alias = alias, Rel = rel, Picked = SelectionChanged };
    }

    private void SelectionChanged() { Raise(nameof(RestoreHead)); Raise(nameof(RestoreSub)); Raise(nameof(RestoreButtons)); CommandManager.InvalidateRequerySuggested(); }
    private bool AllOn => _rows.Count > 0 && _rows.All(r => r.On);
    private ICommand SelectAll => new Command(() => { var on = !AllOn; foreach (var r in _rows) r.On = on; }, () => _rows.Count > 0);
    private ICommand RestoreSelected => new Command(() => RestoreAsync(Collect(_rows.Any(r => r.On) ? [.. _rows.Where(r => r.On).Select(r => (r.Alias, r.Rel, r.IsFolder))] : [(_alias!, _dir, true)])), () => CanChange && (_rows.Any(r => r.On) || !Searching && _alias is not null && _rows.Count > 0));

    private List<RestoreItem> Collect(IReadOnlyList<(string Alias, string Rel, bool Folder)> picks)
    {
        var list = new List<RestoreItem>();
        if (_s.Target is not { } set || _index is null) return list;
        foreach (var (alias, rel, folder) in picks)
        {
            if (_s.Config.Folders.FirstOrDefault(f => f.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase))?.Resolve(_s.Pc) is not { } root) continue;
            foreach (var (r, m) in _index[alias].Files.Where(f => folder ? rel.Length == 0 || f.Key.StartsWith(rel + "\\", StringComparison.OrdinalIgnoreCase) : f.Key.Equals(rel, StringComparison.OrdinalIgnoreCase)))
                list.Add(new(alias, r, set.FilePath(alias, r), Path.Combine(root, r), m.Size, m.ModifiedUtc));
        }
        return list;
    }

    private List<DeletedFile> Hits => Searching ? [.. _deleted.Where(d => Path.GetFileName(d.Rel).Contains(_query.Trim(), StringComparison.CurrentCultureIgnoreCase))] : _deleted;
    public IReadOnlyList<DeletedRow> DeletedRows => [.. Hits.Select(d =>
    {
        var days = (int)Math.Ceiling((d.Since + BackupSet.KeepDeleted - _s.Now).TotalDays);
        return new DeletedRow(Path.GetFileName(d.Rel), $"{Path.Combine(Name(d.Alias), Path.GetDirectoryName(d.Rel) ?? "")}{(d.OldVersion ? T(", alte Version") : "")}", days <= 0 ? T("Läuft ab") : F($"noch {Text.Days(days)}"), days <= 3,
            new Command(() => _s.ItemOf(d) is { } i ? RestoreAsync([i]) : Task.CompletedTask, () => CanChange));
    })];
    public bool NoDeleted => DeletedTab && !_loading && Hits.Count == 0;
    public bool ShowDeletedRows => DeletedTab && !_loading && Hits.Count > 0;
    public bool ShowProgramRows => ProgramsTab && Listed.Count > 0;
    private ICommand DeleteForever => new Command(async () =>
    {
        if (_s.Target is not { } set || !await AskAsync(F($"{Text.Files(_deleted.Count)} löschen?"), T("Danach lässt sich nichts davon wiederherstellen."), T("Löschen"), danger: true)) return;
        var ok = await _s.DeleteAsync(set.DeletedDir);
        Message = ok ? T("Gelöscht") : T("Einiges ließ sich nicht löschen");
    }, () => CanChange && _deleted.Count > 0);

    private async Task RestoreAsync(List<RestoreItem> items)
    {
        if (items.Count == 0 || _s.Target is not { } set || !CanChange) return;
        if (items.FirstOrDefault(i => !Directory.Exists(Path.GetPathRoot(i.Target))) is { } lost)
        {
            await AskAsync(T("Der ursprüngliche Ort fehlt"), F($"Das Laufwerk {Path.GetPathRoot(lost.Target)} ist nicht vorhanden. Schließe es an und versuche es erneut."), T("Verstanden"), info: true);
            return;
        }
        var (all, whole, conflicts) = await Task.Run(() => { var (a, w) = _s.Complete(set, items); return (a, w, a.Count(RestoreEngine.Conflicts)); });
        var mode = ConflictMode.KeepBoth;
        if (whole.Count > 0 && !await AskAsync(T("Ganzen Ordner zurückholen?"), F($"{string.Join(", ", whole.Select(Name))} fehlt auf diesem PC und wird mit {Text.Files(all.Count)} neu angelegt."), T("Wiederherstellen"))) return;
        if (conflicts > 0)
        {
            List<Choice> choices =
            [
                new() { Label = T("Beide behalten"), Value = ConflictMode.KeepBoth, On = true },
                new() { Label = T("Ersetzen"), Note = T("Neuere Änderungen gehen verloren"), Value = ConflictMode.Replace }
            ];
            if (!await AskAsync(conflicts == 1 ? T("Datei gibt es schon") : F($"{conflicts:N0} Dateien gibt es schon"), T("Auf diesem PC liegt eine andere Version."), T("Wiederherstellen"), choices)) return;
            mode = (ConflictMode)choices.First(c => c.On).Value!;
        }
        var r = await _s.RestoreAsync(all, mode);
        Message = Summary(r);
    }

    private static string Summary(RestoreResult r)
    {
        var s = r.Restored == 0 ? r.Complete ? T("Alles schon da") : T("Nichts wiederhergestellt") : F($"{Text.Files(r.Restored)} wiederhergestellt");
        if (r.DiskFull) s += T(", auf diesem PC ist kein Platz mehr");
        else if (r.BackupLost) s += T(", das Laufwerk fehlt");
        else if (r.Cancelled) s += T(", dann angehalten");
        else if (r.Failed.Count > 0) s += F($", {Text.Files(r.Failed.Count)} nicht möglich, zuerst: {r.Failed[0]}");
        return s;
    }
}
