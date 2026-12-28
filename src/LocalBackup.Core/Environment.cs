namespace LocalBackup.Core;

/// <summary>Everything the service needs from the PC. Replaced in tests.</summary>
public interface IPc
{
    string Name { get; }
    string UserProfile { get; }
    string KnownPath(string kind);
    IReadOnlyList<DriveEntry> Drives();
    /// <summary>True if a drive is connected that has to be formatted first.</summary>
    bool HasUnformatted();
    /// <summary>A folder in the network, or null if it cannot be reached right now.</summary>
    DriveEntry? Share(string root);
    /// <summary>Physical disk of a path, or null if Windows does not tell.</summary>
    int? DiskOf(string path);
}

public enum DriveKind { Internal, External, UsbStick, Network }

/// <param name="Root">For example <c>E:\</c></param>
public sealed record DriveEntry(string Root, string Label, DriveKind Kind, string Format, long Size, long Free, int? Disk)
{
    public string Letter { get; init; } = Root.TrimEnd('\\');
}

public static class PathOf
{
    public static string? Resolve(this FolderRef f, IPc pc)
    {
        var p = f.Known is { } k ? pc.KnownPath(k) : f.Path;
        return string.IsNullOrEmpty(p) ? null : p;
    }

    // Tools download these again by themselves.
    private static readonly string[] Caches = [".nuget", ".cache", ".gradle", ".m2", ".npm"];

    /// <summary>
    /// Reads the originals of a folder. For "everything else" that is the user folder without program data (AppData),
    /// caches of developer tools, the registry files of Windows and all folders that have an entry of their own.
    /// </summary>
    public static ScanResult ScanSource(this FolderRef f, IPc pc, IEnumerable<FolderRef> folders, CancellationToken ct = default)
    {
        if (f.Resolve(pc) is not { } root) return new() { Missing = true };
        if (f.Known != KnownFolder.Rest) return Scanner.Scan(root, ct);
        var skip = new HashSet<string>(Caches.Append("AppData"), StringComparer.OrdinalIgnoreCase);
        // Also when switched off: whoever deselects "Videos" does not want to find them here.
        foreach (var p in KnownFolder.All.Where(k => k != KnownFolder.Rest).Select(pc.KnownPath).Concat(folders.Where(x => x is { Active: true, Known: null }).Select(x => x.Path!)))
            if (p.Length > 0 && IsInside(p, root) && Path.GetRelativePath(root, p) is var rel and not ".") skip.Add(rel);
        return Scanner.Scan(root, ct, rel => skip.Contains(rel) || !rel.Contains('\\') && rel.StartsWith("ntuser", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True if "everything else" covers this path.</summary>
    public static bool RestCovers(string path, string profile)
    {
        if (!IsInside(path, profile)) return false;
        var first = Path.GetRelativePath(profile, Normalize(path)).Split('\\')[0];
        return first != "." && !first.Equals("AppData", StringComparison.OrdinalIgnoreCase) && !Caches.Contains(first, StringComparer.OrdinalIgnoreCase);
    }

    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>True if <paramref name="path"/> is <paramref name="folder"/> or lies below it.</summary>
    public static bool IsInside(string path, string folder)
    {
        path = Normalize(path); folder = Normalize(folder);
        return path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder.EndsWith('\\') ? folder : folder + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
