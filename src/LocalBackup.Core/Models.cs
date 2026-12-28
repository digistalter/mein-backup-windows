using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalBackup.Core;

/// <summary>A folder the user wants to protect. Windows folders are stored by kind, so they survive a move or a new user name.</summary>
public sealed class FolderRef
{
    /// <summary>Name of the folder inside the backup. Unique, never contains separators.</summary>
    public string Alias { get; set; } = "";
    /// <summary>Kind of Windows folder (see <see cref="KnownFolder"/>), or null for a folder the user picked.</summary>
    public string? Known { get; set; }
    public string? Path { get; set; }
    /// <summary>False once the user removed the folder; kept so deleted files can still find their way home.</summary>
    public bool Active { get; set; } = true;

    public FolderRef Clone() => (FolderRef)MemberwiseClone();
}

public static class KnownFolder
{
    public const string Desktop = "Desktop", Documents = "Documents", Pictures = "Pictures", Videos = "Videos", Music = "Music";
    /// <summary>Everything else in the user folder. See <see cref="PathOf.ScanSource"/> for what is left out.</summary>
    public const string Rest = "UserProfile";
    public static readonly string[] All = [Desktop, Documents, Pictures, Videos, Music, Rest];

    public static string DefaultAlias(string kind) => kind switch
    {
        Desktop => Words.T("Desktop"), Documents => Words.T("Dokumente"), Pictures => Words.T("Bilder"), Videos => Words.T("Videos"), Music => Words.T("Musik"), Rest => Words.T("Alles Weitere"), _ => kind
    };
}

/// <summary>The self description stored next to the files (backup.json). Everything needed to recover on a new PC.</summary>
public sealed class BackupInfo
{
    public int Version { get; set; } = 1;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Pc { get; set; } = "";
    /// <summary>Language of the folder names inside the backup, "de" or "en". Fixed once the backup exists.</summary>
    public string Names { get; set; } = "de";
    public string UserProfile { get; set; } = "";
    public int Hour { get; set; } = 20;
    /// <summary>Only backed up when the user asks for it.</summary>
    public bool Manual { get; set; }
    /// <summary>The installation that writes here. If another PC took the backup over, this one must keep its hands off.</summary>
    public Guid? Owner { get; set; }
    /// <summary>Files ("folder\path") that could not be brought back to a new PC. They are missing there, but nobody deleted them.</summary>
    public List<string> Waiting { get; set; } = [];
    public DateTimeOffset? LastCompleted { get; set; }
    public List<FolderRef> Folders { get; set; } = [];
    /// <summary>Installed programs, so they can be brought back on a new PC.</summary>
    public List<ProgramEntry> Programs { get; set; } = [];
}

/// <param name="Id">Name in the Windows package manager (winget), or null if the program has to be installed by hand.</param>
public sealed record ProgramEntry(string Name, string? Id)
{
    public bool SameAs(ProgramEntry o) => Id is not null && o.Id is not null ? Id.Equals(o.Id, StringComparison.OrdinalIgnoreCase) : Name.Equals(o.Name, StringComparison.OrdinalIgnoreCase);
}

public enum RunState { None, Ok, Hint, Interrupted, Cancelled, Full, Error }

/// <summary>A folder on another device in the network, for example <c>\\NAS\Backup\</c>.</summary>
public sealed record NetPlace(string Root, string Name, string Host);

/// <summary>Local settings of this installation.</summary>
public sealed class AppConfig
{
    public bool SetupDone { get; set; }
    /// <summary>Identifies this installation, see <see cref="BackupInfo.Owner"/>.</summary>
    public Guid Install { get; set; } = Guid.NewGuid();
    public int Hour { get; set; } = 20;
    /// <summary>No daily backup, the user starts every one.</summary>
    public bool Manual { get; set; }
    /// <summary>The user was already told that the last backup is a while ago.</summary>
    public bool Reminded { get; set; }
    public List<NetPlace> Network { get; set; } = [];
    public List<FolderRef> Folders { get; set; } = [];
    /// <summary>Backup currently in use.</summary>
    public Guid? BackupId { get; set; }
    /// <summary>Every backup this installation ever wrote to. Others belong to another PC or an earlier installation.</summary>
    public List<Guid> OwnIds { get; set; } = [];
    public string DriveName { get; set; } = "";
    public string TargetRoot { get; set; } = "";
    /// <summary>How far the check of older copies got, by "backup id|alias\file".</summary>
    public string Checked { get; set; } = "";
    public DateTimeOffset NextDue { get; set; }
    public bool Pending { get; set; }
    /// <summary>True while files are being copied. Still true at start-up means the last run did not finish.</summary>
    public bool RunActive { get; set; }
    public bool Recovering { get; set; }
    public RunState LastState { get; set; }
    /// <summary>The first few of them, for the overview.</summary>
    public List<string> SkippedFiles { get; set; } = [];
    public int SkippedCount { get; set; }
    public List<string> MissingFolders { get; set; } = [];
    /// <summary>When each folder was last saved, by "backup id|alias".</summary>
    public Dictionary<string, DateTimeOffset> Saved { get; set; } = [];
    public bool TrayHintShown { get; set; }
    public List<ProgramEntry> Programs { get; set; } = [];
    /// <summary>Programs from before a reinstallation that the user may still want back.</summary>
    public List<ProgramEntry> WantedPrograms { get; set; } = [];
}

public enum Op { New, Changed, Deleted, Purged, Skipped, Recovered, Repaired }
public enum SkipReason { None, InUse, ChangedWhileReading, CloudOnly, TooLarge, Error, Damaged }
/// <summary>Missing: the drive was not connected. Gone: the drive was there, but not the backup on it.</summary>
public enum Outcome { Ok, NoChanges, Hint, Interrupted, Cancelled, Full, Missing, Gone, Error, Recovered }
public enum Trigger { First, Scheduled, CaughtUp, Manual, Resumed, Setup }

public sealed record LogItem(Op Op, string Folder, string File, long Size, SkipReason Reason = SkipReason.None);

public sealed class LogEntry
{
    /// <summary>Only this many files are listed per run; the counters are always exact.</summary>
    public const int MaxItems = 2000;

    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset From { get; set; }
    public DateTimeOffset At { get; set; }
    public int Runs { get; set; } = 1;
    public string Drive { get; set; } = "";
    public Trigger Trigger { get; set; }
    public Outcome Outcome { get; set; }
    public int New { get; set; }
    public int Changed { get; set; }
    public int Deleted { get; set; }
    public int Purged { get; set; }
    public int Skipped { get; set; }
    public int Recovered { get; set; }
    /// <summary>Copies that no longer matched their original and were replaced.</summary>
    public int Repaired { get; set; }
    /// <summary>Part of <see cref="Skipped"/>: files that exist only in the cloud.</summary>
    public int CloudOnly { get; set; }
    public int Unchanged { get; set; }
    public long BytesNeeded { get; set; }
    public long BytesFree { get; set; }
    public string? Error { get; set; }
    public List<string> MissingFolders { get; set; } = [];
    public List<LogItem> Items { get; set; } = [];

    private int _extra;

    public void Add(LogItem item)
    {
        switch (item.Op)
        {
            case Op.New: New++; break;
            case Op.Changed: Changed++; break;
            case Op.Deleted: Deleted++; break;
            case Op.Purged: Purged++; break;
            case Op.Skipped: Skipped++; break;
            case Op.Recovered: Recovered++; break;
            case Op.Repaired: Repaired++; break;
        }
        // Whatever needs attention is always listed, no matter how much else happened.
        if (Items.Count < MaxItems || item.Op == Op.Skipped && item.Reason != SkipReason.CloudOnly && _extra++ < 500) Items.Add(item);
    }
}

public sealed record RunProgress(bool Comparing, Op Op, string File, int Done, int Total, double Fraction, bool Checking = false);

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BackupInfo))]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(List<LogEntry>))]
public sealed partial class Json : JsonSerializerContext;

/// <summary>Writes JSON so that a power cut leaves either the old or the new file, never half of one.</summary>
public static class SafeJson
{
    public static void Write<T>(string path, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var s = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            JsonSerializer.Serialize(s, value, type);
            s.Flush(true);
        }
        if (File.Exists(path)) File.Copy(path, path + ".bak", true);
        File.Move(tmp, path, true);
    }

    public static T? Read<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        foreach (var p in new[] { path, path + ".bak" })
        {
            try
            {
                if (!File.Exists(p)) continue;
                using var s = File.OpenRead(p);
                if (JsonSerializer.Deserialize(s, type) is { } v) return v;
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
        return null;
    }
}
