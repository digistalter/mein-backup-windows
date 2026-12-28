namespace LocalBackup.Core;

public readonly record struct FileMeta(long Size, DateTime ModifiedUtc, bool CloudOnly);

/// <summary>Contents of a folder tree. Paths are relative to the root.</summary>
public sealed class ScanResult
{
    public Dictionary<string, FileMeta> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Folders that could not be read. Nothing below them may be treated as deleted.</summary>
    public List<string> Unreadable { get; } = [];
    public bool Missing { get; init; }

    public bool IsUncertain(string rel) => Unreadable.Any(u => u.Length == 0 || rel.StartsWith(u + "\\", StringComparison.OrdinalIgnoreCase) || rel.Equals(u, StringComparison.OrdinalIgnoreCase));
}

public static class Scanner
{
    // Offline, RecallOnOpen, RecallOnDataAccess: the content is only in the cloud, reading it would start a download.
    private const FileAttributes CloudFlags = (FileAttributes)(0x1000 | 0x40000 | 0x400000);
    private static readonly EnumerationOptions Options = new() { AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false };

    public static bool IsIgnored(string name) =>
        name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("~$", StringComparison.Ordinal) || name.StartsWith(FileCopy.TempPrefix, StringComparison.Ordinal);

    /// <summary>Folders that network storage puts next to pictures by itself, for previews and the like.</summary>
    public static bool IsNasFolder(string name) => name is "@eaDir" or ".@__thumb" or "#recycle" or "@Recycle" or ".recycle";

    /// <param name="skip">Decides by relative path what to leave out, including everything below it.</param>
    public static ScanResult Scan(string root, CancellationToken ct = default, Func<string, bool>? skip = null)
    {
        if (!Directory.Exists(root)) return new ScanResult { Missing = true };
        var result = new ScanResult();
        var todo = new Stack<(DirectoryInfo Dir, string Rel)>();
        todo.Push((new DirectoryInfo(root), ""));
        while (todo.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, rel) = todo.Pop();
            try
            {
                foreach (var e in dir.EnumerateFileSystemInfos("*", Options))
                {
                    var path = rel.Length == 0 ? e.Name : rel + "\\" + e.Name;
                    if (e is DirectoryInfo && IsNasFolder(e.Name)) continue;
                    if (skip?.Invoke(path) == true) continue;
                    // Links and junctions lead elsewhere; following them could loop or copy foreign data.
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && e.LinkTarget is not null) continue;
                    if (e is DirectoryInfo d) todo.Push((d, path));
                    else if (e is FileInfo f && !IsIgnored(f.Name))
                    {
                        try { result.Files[path] = new(f.Length, f.LastWriteTimeUtc, (f.Attributes & CloudFlags) != 0); }
                        // A date beyond the year 9999, for example. One odd file must not stop all others.
                        catch (ArgumentOutOfRangeException) { result.Unreadable.Add(path); }
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                result.Unreadable.Add(rel);
            }
        }
        return result;
    }
}
