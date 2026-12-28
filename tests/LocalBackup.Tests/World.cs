using LocalBackup.Core;

namespace LocalBackup.Tests;

public sealed class FakeClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Current = start;
    public override DateTimeOffset GetUtcNow() => Current.ToUniversalTime();
}

public sealed class FakePc(string root) : IPc
{
    public string Name { get; set; } = "TEST-PC";
    public string Home { get; set; } = "home";
    public string UserProfile => Path.Combine(root, Home);
    public long Free = 1L << 40;
    public string Format = "NTFS";
    public List<string> Plugged = ["E"];
    public string KnownPath(string kind) => kind == KnownFolder.Rest ? UserProfile : Path.Combine(UserProfile, kind);
    public string DrivePath(string l) => Path.Combine(root, "drive" + l) + "\\";
    public IReadOnlyList<DriveEntry> Drives() => [.. Plugged.Select(l => new DriveEntry(DrivePath(l), "Drive " + l, DriveKind.External, Format, 1L << 41, Free, null))];
    /// <summary>Folders on pretended devices in the network.</summary>
    public List<string> Reachable = [];
    public DriveEntry? Share(string root) => Reachable.Contains(root) ? new(root, "Backup", DriveKind.Network, "NTFS", 1L << 41, Free, null) : null;
    public bool HasUnformatted() => false;
    public int? DiskOf(string path) => null;
}

/// <summary>A small PC with folders, a pluggable drive and a clock, all below a temporary folder.</summary>
public sealed class World : IDisposable
{
    public readonly string Root = Path.Combine(Path.GetTempPath(), "lbtest-" + Guid.NewGuid().ToString("N"));
    public readonly FakePc Pc;
    public readonly FakeClock Clock = new(new DateTimeOffset(new DateTime(2026, 6, 1, 12, 0, 0)));
    public BackupService Service;
    public readonly List<Notice> Notices = [];
    private int _install;

    public World()
    {
        Pc = new(Root);
        foreach (var k in KnownFolder.All) Directory.CreateDirectory(Pc.KnownPath(k));
        Directory.CreateDirectory(Pc.DrivePath("E")); Directory.CreateDirectory(Pc.DrivePath("F"));
        Service = Start();
    }

    /// <summary>Starts the app (again), reading its settings from disk.</summary>
    public BackupService Start()
    {
        Service = new(Pc, Path.Combine(Root, "data" + _install), Clock);
        Service.Notified += (n, _) => Notices.Add(n);
        return Service;
    }

    /// <summary>New system disk: files and settings are gone, only the backup drive survives.</summary>
    public BackupService NewPc(string home)
    {
        BackupSet.DeleteTree(Pc.UserProfile);
        Pc.Home = home; _install++;
        foreach (var k in KnownFolder.All) Directory.CreateDirectory(Pc.KnownPath(k));
        return Start();
    }

    public async Task Setup(params string[] known)
    {
        var folders = new List<FolderRef>();
        foreach (var k in known.Length > 0 ? known : [KnownFolder.Documents, KnownFolder.Pictures]) Service.AddFolder(folders, k, null);
        await Service.CompleteSetupAsync(Pc.DrivePath("E"), 20, folders);
    }

    public string Doc(string rel) => Path.Combine(Pc.KnownPath(KnownFolder.Documents), rel);
    public string Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        // Distinct times, independent of how fast the test runs.
        File.SetLastWriteTimeUtc(path, Clock.Current.UtcDateTime.AddSeconds(-10));
        return path;
    }
    public void Pass(TimeSpan t) => Clock.Current += t;
    public async Task<LogEntry> Run() { Pass(TimeSpan.FromMinutes(1)); await Service.RunAsync(Trigger.Manual); return Service.Log[0]; }
    public BackupSet Set => Service.Target!;
    public string? Stored(string alias, string rel) => File.Exists(Set.FilePath(alias, rel)) ? File.ReadAllText(Set.FilePath(alias, rel)) : null;

    private Action<string>? _damage;
    /// <summary>Plays a drive that stores something else than it was given.</summary>
    public void Damage(Func<bool> now)
    {
        lock (typeof(FileCopy)) FileCopy.BeforeCheck -= _damage;
        _damage = p => { if (p.StartsWith(Root, StringComparison.OrdinalIgnoreCase) && now()) Flip(p); };
        lock (typeof(FileCopy)) FileCopy.BeforeCheck += _damage;
    }
    /// <summary>Changes one byte but neither size nor date.</summary>
    public static void Flip(string path)
    {
        var date = File.GetLastWriteTimeUtc(path);
        var b = File.ReadAllBytes(path);
        if (b.Length == 0) return;
        b[b.Length / 2] ^= 4;
        File.WriteAllBytes(path, b); File.SetLastWriteTimeUtc(path, date);
    }

    public void Dispose()
    {
        lock (typeof(FileCopy)) FileCopy.BeforeCheck -= _damage;
        try { BackupSet.DeleteTree(Root); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
