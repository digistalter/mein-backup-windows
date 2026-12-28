using System.Globalization;

namespace LocalBackup.Core;

/// <summary>A file that was deleted or replaced in the original and is kept for a while.</summary>
public sealed record DeletedFile(string Alias, string Rel, string FullPath, long Size, DateTime ModifiedUtc, DateTimeOffset Since, bool OldVersion);

/// <summary>
/// One backup on a drive. Plain files, readable without this app:
/// <code>
/// E:\Backup\MY-PC\backup.json            what this is and where it came from
/// E:\Backup\MY-PC\Dateien\Bilder\...     current state
/// E:\Backup\MY-PC\Geloescht\{time}\geloescht|version\Bilder\...
/// </code>
/// </summary>
public sealed class BackupSet
{
    public const string Container = "Backup", InfoName = "backup.json";
    private const string StampFormat = "yyyy-MM-dd_HH-mm-ss";
    public static readonly TimeSpan KeepDeleted = TimeSpan.FromDays(30);

    private BackupSet(string root, string driveRoot, BackupInfo info) { Root = root; DriveRoot = driveRoot; Info = info; }

    public string Root { get; }
    public string DriveRoot { get; }
    public BackupInfo Info { get; }
    public string FilesDir => Path.Combine(Root, German ? "Dateien" : "Files");
    public string DeletedDir => Path.Combine(Root, German ? "Geloescht" : "Deleted");
    private bool German => Info.Names == "de";
    public string TempDir => Path.Combine(Root, ".tmp");
    private string InfoPath => Path.Combine(Root, InfoName);

    public bool IsAlive => File.Exists(InfoPath);
    public bool HasFiles => IsAlive && Directory.Exists(FilesDir) && Directory.EnumerateFiles(FilesDir, "*", SearchOption.AllDirectories).Any();

    public static IReadOnlyList<BackupSet> FindAll(IEnumerable<DriveEntry> drives)
    {
        var list = new List<BackupSet>();
        foreach (var drive in drives)
        {
            try
            {
                var dir = Path.Combine(drive.Root, Container);
                if (!Directory.Exists(dir)) continue;
                foreach (var root in Directory.GetDirectories(dir))
                    if (SafeJson.Read(Path.Combine(root, InfoName), Json.Default.BackupInfo) is { Version: 1 } info && info.Folders.All(f => IsValidAlias(f.Alias)))
                        list.Add(new(root, drive.Root, info));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    public static BackupSet Create(string driveRoot, BackupInfo info)
    {
        var name = string.Concat(info.Pc.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim(' ', '.');
        if (name.Length == 0) name = "PC";
        var root = Path.Combine(driveRoot, Container, name);
        for (var i = 2; Directory.Exists(root) || File.Exists(root); i++) root = Path.Combine(driveRoot, Container, $"{name}-{i}");
        var set = new BackupSet(root, driveRoot, info);
        Directory.CreateDirectory(set.FilesDir);
        set.SaveInfo();
        return set;
    }

    /// <summary>True if another PC has taken the backup over in the meantime. Looks at the drive, not at what was read earlier.</summary>
    public bool IsTakenFrom(Guid? owner) => owner is not null && SafeJson.Read(InfoPath, Json.Default.BackupInfo) is { Owner: { } now } && now != owner;

    public void SaveInfo() => SafeJson.Write(InfoPath, Info, Json.Default.BackupInfo);

    /// <summary>The description comes from a drive and may be damaged or manipulated, so names must not lead out of the backup.</summary>
    public static bool IsValidAlias(string a) => a.Length > 0 && a is not ("." or "..") && a.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    public static bool IsPartOfBackup(string dir) => File.Exists(Path.Combine(dir, InfoName)) || Path.GetDirectoryName(dir) is { } parent && File.Exists(Path.Combine(parent, InfoName));

    private string DeletedKind(bool oldVersion) => oldVersion ? "version" : German ? "geloescht" : "deleted";

    public string FilePath(string alias, string rel) => Path.Combine(FilesDir, alias, rel);

    public IEnumerable<string> StoredAliases() => Directory.Exists(FilesDir) ? Directory.GetDirectories(FilesDir).Select(d => Path.GetFileName(d)!).Where(n => !Scanner.IsNasFolder(n)) : [];

    /// <summary>
    /// Reads what is stored for a folder. An incomplete view would lead to wrong decisions, so any doubt is an error.
    /// Windows also says "not there" when a connection drops; listing the folder above tells the two apart.
    /// </summary>
    public Dictionary<string, FileMeta> Stored(string alias, CancellationToken ct = default)
    {
        var r = Scanner.Scan(Path.Combine(FilesDir, alias), ct);
        if (r.Unreadable.Count > 0) throw new IOException($"Cannot read '{alias}\\{r.Unreadable[0]}' in the backup.");
        if (r.Missing && Directory.GetDirectories(Root).Contains(FilesDir, StringComparer.OrdinalIgnoreCase) && Directory.GetDirectories(FilesDir).Any(d => Path.GetFileName(d).Equals(alias, StringComparison.OrdinalIgnoreCase)))
            throw new IOException($"Cannot read '{alias}' in the backup.");
        if (!IsAlive) throw new DirectoryNotFoundException(Root);
        return r.Files;
    }

    // ---- Deleted files

    public static string Stamp(DateTimeOffset at) => at.LocalDateTime.ToString(StampFormat, CultureInfo.InvariantCulture);

    public IEnumerable<(string Dir, DateTimeOffset At)> Batches()
    {
        if (!Directory.Exists(DeletedDir)) yield break;
        foreach (var d in Directory.GetDirectories(DeletedDir))
            if (DateTime.TryParseExact(Path.GetFileName(d), StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t))
                yield return (d, new DateTimeOffset(t));
    }

    public List<DeletedFile> Deleted(CancellationToken ct = default)
    {
        var list = new List<DeletedFile>();
        foreach (var (dir, at) in Batches()) list.AddRange(BatchFiles(dir, at, ct));
        return [.. list.OrderByDescending(f => f.Since).ThenBy(f => f.Rel, StringComparer.CurrentCultureIgnoreCase)];
    }

    public IEnumerable<DeletedFile> BatchFiles(string dir, DateTimeOffset at, CancellationToken ct = default)
    {
        foreach (var kind in new[] { DeletedKind(false), DeletedKind(true) })
        {
            var kindDir = Path.Combine(dir, kind);
            if (!Directory.Exists(kindDir)) continue;
            foreach (var aliasDir in Directory.GetDirectories(kindDir))
                foreach (var (rel, m) in Scanner.Scan(aliasDir, ct).Files)
                    yield return new(Path.GetFileName(aliasDir), rel, Path.Combine(aliasDir, rel), m.Size, m.ModifiedUtc, at, kind == DeletedKind(true));
        }
    }

    /// <summary>Moves a stored file aside. Returns where it went, so the move can be undone.</summary>
    public string SetAside(string alias, string rel, DateTimeOffset at, bool oldVersion)
    {
        var target = Path.Combine(DeletedDir, Stamp(at), DeletedKind(oldVersion), alias, rel);
        FileCopy.Target(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var free = target;
            for (var i = 2; File.Exists(free); i++) free = Path.Combine(Path.GetDirectoryName(target)!, $"{Path.GetFileNameWithoutExtension(target)} ({i}){Path.GetExtension(target)}");
            target = free;
            File.Move(FilePath(alias, rel), target);
            return 0;
        });
        return target;
    }

    public static void DeleteTree(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            if ((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, true);
    }

    /// <summary>Removes empty folders from <paramref name="dir"/> upwards, but never <paramref name="stop"/> itself.</summary>
    public static void RemoveEmpty(string? dir, string stop)
    {
        try
        {
            while (dir is not null && dir.Length > stop.Length && PathOf.IsInside(dir, stop) && (!Directory.Exists(dir) || !Directory.EnumerateFileSystemEntries(dir).Any()))
            {
                if (Directory.Exists(dir)) Directory.Delete(dir);
                dir = Path.GetDirectoryName(dir);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
